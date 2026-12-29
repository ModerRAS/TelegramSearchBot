using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TelegramSearchBot.Common;
using TelegramSearchBot.Helper;
using TelegramSearchBot.Interop;

namespace TelegramSearchBot.Manager
{
    /// <summary>
    /// Runs TinyASR (https://huggingface.co/TelegramMessenger/TinyASR) through its native C API.
    /// Audio is mono 16 kHz float PCM. Models bundled under Models/TinyASR in the app directory are preferred;
    /// missing .tzf.gz models and silero_vad.onnx.gz are downloaded on first use.
    /// </summary>
    public sealed class TinyASRManager : IDisposable
    {
        private const string ModelRepository = "https://huggingface.co/TelegramMessenger/TinyASR/resolve/main/models/";
        private const int ErrorBufferSize = 2048;
        private const int ChunkSamples = 16000;

        private readonly ILogger<TinyASRManager> logger;
        private readonly SemaphoreSlim semaphore = new(1, 1);
        private IntPtr modelsHandle = IntPtr.Zero;
        private string loadedModel;
        private bool disposed;

        public string ModelsDir { get; }
        public string BundledModelsDir { get; }

        public TinyASRManager(ILogger<TinyASRManager> logger)
            : this(logger, Path.Combine(Env.WorkDir, "Models", "TinyASR"), Path.Combine(AppContext.BaseDirectory, "Models", "TinyASR"))
        {
        }

        internal TinyASRManager(ILogger<TinyASRManager> logger, string modelsDir, string bundledModelsDir)
        {
            this.logger = logger;
            ModelsDir = modelsDir;
            BundledModelsDir = bundledModelsDir;
        }

        public async Task<string> ExecuteAsync(Stream wavStream, string modelName, string language, CancellationToken ct = default)
        {
            try
            {
                modelName = NormalizeToken(modelName, "zh");
                language = NormalizeToken(language, "zh");
                var wav = ReadAll(wavStream);
                var pcm = DecodeWavToMono16k(wav);

                await semaphore.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    ObjectDisposedException.ThrowIf(disposed, this);
                    var (asrPath, vadPath) = await EnsureModelFilesAsync(modelName, ct).ConfigureAwait(false);
                    EnsureModelLoaded(modelName, asrPath, vadPath);
                    return Transcribe(pcm, language, modelName);
                }
                finally
                {
                    semaphore.Release();
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "TinyASR transcription failed");
                return string.Empty;
            }
        }

        private static byte[] ReadAll(Stream stream)
        {
            if (stream is MemoryStream memoryStream)
            {
                return memoryStream.ToArray();
            }
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }

        internal static string NormalizeToken(string value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return fallback;
            }
            value = value.Trim();
            foreach (var c in value)
            {
                if (!char.IsLetterOrDigit(c) && c != '-' && c != '_')
                {
                    throw new ArgumentException($"Invalid TinyASR model/language value: {value}");
                }
            }
            return value;
        }

        private async Task<(string AsrPath, string VadPath)> EnsureModelFilesAsync(string modelName, CancellationToken ct)
        {
            var asrPath = await EnsureModelFileAsync(modelName + ".tzf.gz", modelName + ".tzf", ct).ConfigureAwait(false);
            var vadPath = await EnsureModelFileAsync("silero_vad.onnx.gz", "silero_vad.onnx", ct).ConfigureAwait(false);
            return (asrPath, vadPath);
        }

        private async Task<string> EnsureModelFileAsync(string remoteFileName, string localFileName, CancellationToken ct)
        {
            var bundledPath = ResolveBundledAssetPath(localFileName);
            if (bundledPath != null)
            {
                logger.LogInformation("Using bundled TinyASR asset {Path}", bundledPath);
                return bundledPath;
            }

            Directory.CreateDirectory(ModelsDir);
            var targetPath = Path.Combine(ModelsDir, localFileName);
            await EnsureExtractedAsync(remoteFileName, targetPath, ct).ConfigureAwait(false);
            return targetPath;
        }

        internal string ResolveBundledAssetPath(string localFileName)
        {
            var path = Path.Combine(BundledModelsDir, localFileName);
            return File.Exists(path) && new FileInfo(path).Length > 0 ? path : null;
        }

        private async Task EnsureExtractedAsync(string remoteFileName, string targetPath, CancellationToken ct)
        {
            if (File.Exists(targetPath) && new FileInfo(targetPath).Length > 0)
            {
                return;
            }

            var url = ModelRepository + remoteFileName;
            var tempPath = targetPath + ".download";
            logger.LogInformation("Downloading TinyASR asset {Url}", url);
            try
            {
                using var client = HttpClientHelper.CreateProxyHttpClient();
                using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                await using var network = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var gzip = new GZipStream(network, CompressionMode.Decompress);
                await using var file = File.Create(tempPath);
                await gzip.CopyToAsync(file, ct).ConfigureAwait(false);
                await file.FlushAsync(ct).ConfigureAwait(false);
                file.Close();
                File.Move(tempPath, targetPath, overwrite: true);
                logger.LogInformation("TinyASR asset saved to {Path}", targetPath);
            }
            catch
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
                throw;
            }
        }

        private void EnsureModelLoaded(string modelName, string asrPath, string vadPath)
        {
            if (modelsHandle != IntPtr.Zero && string.Equals(loadedModel, modelName, StringComparison.Ordinal))
            {
                return;
            }

            if (modelsHandle != IntPtr.Zero)
            {
                TinyASRNative.tinyasr_free(modelsHandle);
                modelsHandle = IntPtr.Zero;
                loadedModel = null;
            }

            var err = Marshal.AllocHGlobal(ErrorBufferSize);
            try
            {
                Marshal.WriteByte(err, 0);
                var handle = TinyASRNative.tinyasr_load_file(asrPath, vadPath, err, ErrorBufferSize);
                if (handle == IntPtr.Zero)
                {
                    throw new InvalidOperationException($"Failed to load TinyASR model '{modelName}': {ReadError(err)}");
                }
                TinyASRNative.tinyasr_set_threads(handle, (uint)Math.Clamp(Environment.ProcessorCount, 1, 16));
                modelsHandle = handle;
                loadedModel = modelName;
                logger.LogInformation("TinyASR model {Model} loaded; languages: {Languages}", modelName, DescribeLanguages(handle));
            }
            finally
            {
                Marshal.FreeHGlobal(err);
            }
        }

        private static string DescribeLanguages(IntPtr models)
        {
            var count = TinyASRNative.tinyasr_lang_count(models);
            var languages = new List<string>((int)Math.Min(count, 16));
            for (uint i = 0; i < count && i < 16; i++)
            {
                languages.Add(Marshal.PtrToStringUTF8(TinyASRNative.tinyasr_lang(models, i)));
            }
            return string.Join(", ", languages);
        }

        private string Transcribe(float[] pcm, string language, string modelName)
        {
            var err = Marshal.AllocHGlobal(ErrorBufferSize);
            IntPtr file = IntPtr.Zero;
            try
            {
                Marshal.WriteByte(err, 0);
                file = TinyASRNative.tinyasr_file_new(modelsHandle, language, 0, err, ErrorBufferSize);
                if (file == IntPtr.Zero)
                {
                    throw new InvalidOperationException($"Failed to start TinyASR recognition for model '{modelName}' and language '{language}': {ReadError(err)}");
                }

                var jsonArrays = new List<string>();
                void Drain()
                {
                    while (true)
                    {
                        var ptr = TinyASRNative.tinyasr_file_next(file);
                        if (ptr == IntPtr.Zero)
                        {
                            break;
                        }
                        var json = Marshal.PtrToStringUTF8(ptr);
                        if (!string.IsNullOrEmpty(json))
                        {
                            jsonArrays.Add(json);
                        }
                    }
                }

                for (var offset = 0; offset < pcm.Length; offset += ChunkSamples)
                {
                    var count = Math.Min(ChunkSamples, pcm.Length - offset);
                    var chunk = new float[count];
                    Array.Copy(pcm, offset, chunk, 0, count);
                    TinyASRNative.tinyasr_file_push(file, chunk, (nuint)count);
                    Drain();
                }
                TinyASRNative.tinyasr_file_finish(file);
                Drain();

                return BuildSrtFromSegments(jsonArrays);
            }
            finally
            {
                if (file != IntPtr.Zero)
                {
                    TinyASRNative.tinyasr_file_free(file);
                }
                Marshal.FreeHGlobal(err);
            }
        }

        private static string ReadError(IntPtr err)
        {
            var message = Marshal.PtrToStringUTF8(err);
            return string.IsNullOrWhiteSpace(message) ? "unknown error" : message;
        }

        internal const double MaxSubtitleDurationSeconds = 7.0;
        internal const double SubtitleGapSeconds = 0.8;

        /// <summary>
        /// Converts the JSON arrays returned by tinyasr_file_next (each item: {"text","start","end"}) into SRT.
        /// TinyASR emits one item per word / character, so items are grouped into subtitle cues at sentence
        /// punctuation, pauses or when a cue would run too long, instead of emitting one cue per word.
        /// </summary>
        internal static string BuildSrtFromSegments(IEnumerable<string> jsonArrays)
        {
            var fragments = new List<SubtitleFragment>();
            foreach (var json in jsonArrays)
            {
                if (string.IsNullOrWhiteSpace(json))
                {
                    continue;
                }
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }
                foreach (var segment in document.RootElement.EnumerateArray())
                {
                    var text = segment.TryGetProperty("text", out var textElement) ? textElement.GetString() : null;
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        continue;
                    }
                    var start = GetDouble(segment, "start");
                    var end = GetDouble(segment, "end");
                    if (end < start)
                    {
                        end = start;
                    }
                    var join = segment.TryGetProperty("join", out var joinElement)
                        && joinElement.ValueKind == JsonValueKind.True;
                    fragments.Add(new SubtitleFragment(text.Trim(), start, end, join));
                }
            }

            var builder = new StringBuilder();
            var index = 1;
            var group = new List<SubtitleFragment>();
            foreach (var fragment in fragments)
            {
                if (group.Count > 0 && ShouldStartNewGroup(group, fragment))
                {
                    AppendCue(builder, ref index, group);
                    group.Clear();
                }
                group.Add(fragment);
            }
            if (group.Count > 0)
            {
                AppendCue(builder, ref index, group);
            }
            return builder.ToString().TrimEnd();
        }

        private static bool ShouldStartNewGroup(List<SubtitleFragment> group, SubtitleFragment next)
        {
            var first = group[0];
            var previous = group[^1];
            if (next.Start - previous.End >= SubtitleGapSeconds)
            {
                return true;
            }
            if (next.End - first.Start > MaxSubtitleDurationSeconds)
            {
                return true;
            }
            var lastChar = previous.Text[^1];
            return lastChar is '。' or '！' or '？' or '.' or '!' or '?' or ';' or '；' or '…';
        }

        private static void AppendCue(StringBuilder builder, ref int index, List<SubtitleFragment> group)
        {
            var text = new StringBuilder();
            for (var i = 0; i < group.Count; i++)
            {
                var fragment = group[i];
                if (i > 0 && NeedsSpace(group[i - 1], fragment))
                {
                    text.Append(' ');
                }
                text.Append(fragment.Text);
            }
            builder.Append(index.ToString(CultureInfo.InvariantCulture)).Append('\n');
            builder.Append(FormatSrtTime(group[0].Start)).Append(" --> ").Append(FormatSrtTime(group[^1].End)).Append('\n');
            builder.Append(text).Append("\n\n");
            index++;
        }

        private static bool NeedsSpace(SubtitleFragment previous, SubtitleFragment next)
        {
            if (next.JoinWithPrevious)
            {
                return false;
            }
            if (IsCjk(previous.Text[^1]) || IsCjk(next.Text[0]))
            {
                return false;
            }
            return true;
        }

        private static bool IsCjk(char c) =>
            c is (>= '\u2E80' and <= '\u9FFF')
                or (>= '\uF900' and <= '\uFAFF')
                or (>= '\uFF00' and <= '\uFFEF');

        private readonly record struct SubtitleFragment(string Text, double Start, double End, bool JoinWithPrevious);

        private static double GetDouble(JsonElement element, string propertyName)
        {
            if (!element.TryGetProperty(propertyName, out var property))
            {
                return 0;
            }
            return property.ValueKind == JsonValueKind.Number && property.TryGetDouble(out var value) ? value : 0;
        }

        private static string FormatSrtTime(double seconds)
        {
            if (double.IsNaN(seconds) || seconds < 0)
            {
                seconds = 0;
            }
            return TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss\,fff", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Decodes PCM16/PCM24/PCM32/float32 WAV (any channel count) to mono 16 kHz float samples in [-1, 1].
        /// </summary>
        internal static float[] DecodeWavToMono16k(byte[] wav)
        {
            if (wav == null || wav.Length < 44 || Encoding.ASCII.GetString(wav, 0, 4) != "RIFF" || Encoding.ASCII.GetString(wav, 8, 4) != "WAVE")
            {
                throw new InvalidDataException("Input is not a RIFF/WAVE stream");
            }

            int formatTag = 0, channels = 0, sampleRate = 0, bitsPerSample = 0, blockAlign = 0, fmtBody = -1, fmtSize = 0;
            int dataOffset = -1, dataLength = 0;
            var position = 12;
            while (position + 8 <= wav.Length)
            {
                var id = Encoding.ASCII.GetString(wav, position, 4);
                var size = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(position + 4, 4));
                var body = position + 8;
                if (size < 0)
                {
                    break;
                }
                if (id == "fmt " && body + Math.Min(size, 40) <= wav.Length && size >= 16)
                {
                    fmtBody = body;
                    fmtSize = size;
                    formatTag = BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(body, 2));
                    channels = BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(body + 2, 2));
                    sampleRate = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(body + 4, 4));
                    blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(body + 12, 2));
                    bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(body + 14, 2));
                }
                else if (id == "data")
                {
                    dataOffset = body;
                    dataLength = Math.Min(size, wav.Length - body);
                    break;
                }
                position = body + size + (size & 1);
            }

            if (fmtBody < 0 || dataOffset < 0 || channels <= 0 || sampleRate <= 0 || bitsPerSample <= 0)
            {
                throw new InvalidDataException("WAV is missing fmt/data chunks");
            }
            if (formatTag == 0xFFFE && fmtSize >= 40 && fmtBody + 24 <= wav.Length)
            {
                formatTag = BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(fmtBody + 24, 2));
            }
            if (formatTag != 1 && formatTag != 3)
            {
                throw new NotSupportedException($"Unsupported WAV format tag: {formatTag}");
            }

            var bytesPerSample = bitsPerSample / 8;
            if (bytesPerSample <= 0 || (formatTag == 1 && bytesPerSample > 4) || (formatTag == 3 && bitsPerSample != 32))
            {
                throw new NotSupportedException($"Unsupported WAV sample format: tag={formatTag}, bits={bitsPerSample}");
            }
            var frameSize = blockAlign > 0 ? blockAlign : bytesPerSample * channels;
            if (frameSize < bytesPerSample * channels)
            {
                throw new InvalidDataException("Invalid WAV block alignment");
            }
            var frames = dataLength / frameSize;
            if (frames <= 0)
            {
                return Array.Empty<float>();
            }

            var mono = new float[frames];
            for (var frame = 0; frame < frames; frame++)
            {
                var frameOffset = dataOffset + frame * frameSize;
                double sum = 0;
                for (var channel = 0; channel < channels; channel++)
                {
                    var offset = frameOffset + channel * bytesPerSample;
                    float sample;
                    if (formatTag == 3)
                    {
                        sample = BinaryPrimitives.ReadSingleLittleEndian(wav.AsSpan(offset, 4));
                    }
                    else
                    {
                        sample = bitsPerSample switch
                        {
                            8 => (wav[offset] - 128) / 128f,
                            16 => BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(offset, 2)) / 32768f,
                            24 => ReadInt24(wav, offset) / 8388608f,
                            32 => BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(offset, 4)) / 2147483648f,
                            _ => throw new NotSupportedException($"Unsupported PCM bit depth: {bitsPerSample}")
                        };
                    }
                    sum += sample;
                }
                mono[frame] = Math.Clamp((float)(sum / channels), -1f, 1f);
            }

            if (sampleRate == 16000)
            {
                return mono;
            }

            var outputLength = Math.Max(1, (int)Math.Round(mono.Length * 16000.0 / sampleRate));
            var resampled = new float[outputLength];
            var step = sampleRate / 16000.0;
            for (var i = 0; i < outputLength; i++)
            {
                var source = i * step;
                var left = Math.Min((int)source, mono.Length - 1);
                var right = Math.Min(left + 1, mono.Length - 1);
                var fraction = source - left;
                resampled[i] = (float)(mono[left] * (1 - fraction) + mono[right] * fraction);
            }
            return resampled;
        }

        private static int ReadInt24(byte[] buffer, int offset)
        {
            var value = buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16);
            if ((value & 0x800000) != 0)
            {
                value |= unchecked((int)0xFF000000);
            }
            return value;
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            if (modelsHandle != IntPtr.Zero)
            {
                TinyASRNative.tinyasr_free(modelsHandle);
                modelsHandle = IntPtr.Zero;
            }
            semaphore.Dispose();
        }
    }
}
