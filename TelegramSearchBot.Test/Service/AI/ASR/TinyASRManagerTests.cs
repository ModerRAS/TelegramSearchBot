using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using TelegramSearchBot.Manager;
using Xunit;

namespace TelegramSearchBot.Test.Service.AI.ASR;

public class TinyASRManagerTests
{
    [Fact]
    public void ResolveBundledAssetPath_PrefersNonEmptyBundledFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "tinyasr-bundle-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var bundled = Path.Combine(root, "bundled");
            Directory.CreateDirectory(bundled);
            var modelPath = Path.Combine(bundled, "zh.tzf");
            File.WriteAllBytes(modelPath, new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(bundled, "empty.tzf"), Array.Empty<byte>());
            using var manager = new TinyASRManager(
                NullLogger<TinyASRManager>.Instance,
                Path.Combine(root, "models"),
                bundled);

            Assert.Equal(modelPath, manager.ResolveBundledAssetPath("zh.tzf"));
            Assert.Null(manager.ResolveBundledAssetPath("empty.tzf"));
            Assert.Null(manager.ResolveBundledAssetPath("missing.tzf"));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void BuildSrtFromSegments_GroupsChineseWordsIntoReadableCues()
    {
        var chunks = new[]
        {
            "[{\"text\":\"今\",\"start\":0.12,\"end\":0.16},{\"text\":\"天\",\"start\":0.16,\"end\":0.20,\"join\":true},{\"text\":\"好。\",\"start\":0.20,\"end\":0.50,\"join\":true}]",
            "[{\"text\":\"再\",\"start\":0.60,\"end\":0.70},{\"text\":\"见\",\"start\":0.70,\"end\":0.80,\"join\":true}]",
        };

        var srt = TinyASRManager.BuildSrtFromSegments(chunks);

        Assert.Contains("1\n00:00:00,120 --> 00:00:00,500\n今天好。", srt);
        Assert.Contains("2\n00:00:00,600 --> 00:00:00,800\n再见", srt);
    }

    [Fact]
    public void BuildSrtFromSegments_KeepsSpacesBetweenLatinWords()
    {
        var chunk = "[{\"text\":\"hello\",\"start\":0,\"end\":0.2},{\"text\":\"world.\",\"start\":0.2,\"end\":0.4},{\"text\":\"next\",\"start\":0.5,\"end\":0.8}]";

        var srt = TinyASRManager.BuildSrtFromSegments(new[] { chunk });

        Assert.Contains("1\n00:00:00,000 --> 00:00:00,400\nhello world.", srt);
        Assert.Contains("2\n00:00:00,500 --> 00:00:00,800\nnext", srt);
    }

    [Fact]
    public void BuildSrtFromSegments_SplitsCueAfterPause()
    {
        var chunk = "[{\"text\":\"first\",\"start\":0,\"end\":0.5},{\"text\":\"second\",\"start\":2.0,\"end\":2.4}]";

        var srt = TinyASRManager.BuildSrtFromSegments(new[] { chunk });

        Assert.Contains("1\n00:00:00,000 --> 00:00:00,500\nfirst", srt);
        Assert.Contains("2\n00:00:02,000 --> 00:00:02,400\nsecond", srt);
    }

    [Fact]
    public void NormalizeToken_RejectsPathTraversal()
    {
        Assert.Throws<ArgumentException>(() => TinyASRManager.NormalizeToken("../../models/zh", "zh"));
        Assert.Equal("zh-Hant", TinyASRManager.NormalizeToken(" zh-Hant ", "zh"));
    }

    [Fact]
    public void DecodeWavToMono16k_ReadsPcm16Samples()
    {
        short[] samples = { 0x4000, -0x4000, 0x2000 };
        var wav = BuildWav(samples, channels: 1, sampleRate: 16000);

        var pcm = TinyASRManager.DecodeWavToMono16k(wav);

        Assert.Equal(3, pcm.Length);
        Assert.InRange(pcm[0], 0.499f, 0.501f);
        Assert.InRange(pcm[1], -0.501f, -0.499f);
        Assert.InRange(pcm[2], 0.249f, 0.251f);
    }

    [Fact]
    public void DecodeWavToMono16k_DownmixesStereo()
    {
        short[] samples = { 0x4000, -0x4000 };
        var wav = BuildWav(samples, channels: 2, sampleRate: 16000);

        var pcm = TinyASRManager.DecodeWavToMono16k(wav);

        var sample = Assert.Single(pcm);
        Assert.InRange(sample, -0.001f, 0.001f);
    }

    private static byte[] BuildWav(short[] samples, short channels, int sampleRate)
    {
        var dataLength = samples.Length * 2;
        var buffer = new byte[44 + dataLength];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(buffer, 0);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(4), 36 + dataLength);
        Encoding.ASCII.GetBytes("WAVE").CopyTo(buffer, 8);
        Encoding.ASCII.GetBytes("fmt ").CopyTo(buffer, 12);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(22), channels);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(24), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(28), sampleRate * channels * 2);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(32), (short)(channels * 2));
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(34), 16);
        Encoding.ASCII.GetBytes("data").CopyTo(buffer, 36);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(40), dataLength);
        for (var i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(44 + i * 2), samples[i]);
        }
        return buffer;
    }
}
