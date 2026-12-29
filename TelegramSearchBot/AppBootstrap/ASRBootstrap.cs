using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FFMpegCore.Extend;
using Microsoft.Extensions.Logging;
using Serilog;
using StackExchange.Redis;
using TelegramSearchBot.Interface.Controller;
using TelegramSearchBot.Manager;
using TelegramSearchBot.Service.AI.ASR;
using Whisper.net;
using Whisper.net.Ggml;

namespace TelegramSearchBot.AppBootstrap {
    public class ASRBootstrap : AppBootstrap {
        public static async Task Process(string[] args) {
            ConnectionMultiplexer redis = ConnectionMultiplexer.Connect($"localhost:{args[1]}");
            IDatabase db = redis.GetDatabase();
            var loggerFactory = new LoggerFactory().AddSerilog();
            var logger = loggerFactory.CreateLogger("ASRBootstrap");
            WhisperManager whisper = null;
            TinyASRManager tinyAsr = null;
            var before = DateTime.UtcNow;
            while (DateTime.UtcNow - before < TimeSpan.FromMinutes(10) ||
                   db.ListLength("ASRTasks") > 0) {
                if (db.ListLength("ASRTasks") == 0) {
                    Task.Delay(1000).Wait();
                    continue;
                }

                var task = db.ListLeftPop("ASRTasks").ToString();
                var payload = db.StringGetDelete($"ASRPost-{task}").ToString();
                var request = ParseRequest(payload);
                var engine = ASREngine.Normalize(request.Engine);
                try {
                    var wave = await IProcessAudio.ConvertToWav(request.Path);
                    using MemoryStream stream = new MemoryStream(wave);
                    string response;
                    if (engine == ASREngine.TinyASR) {
                        tinyAsr ??= new TinyASRManager(loggerFactory.CreateLogger<TinyASRManager>());
                        logger.LogInformation("ASR task {Task} using TinyASR model={Model} language={Language}", task, request.TinyASRModel, request.TinyASRLanguage);
                        response = await tinyAsr.ExecuteAsync(stream, request.TinyASRModel, request.TinyASRLanguage);
                    } else {
                        whisper ??= new WhisperManager(loggerFactory.CreateLogger<WhisperManager>());
                        logger.LogInformation("ASR task {Task} using Whisper", task);
                        response = await whisper.ExecuteAsync(stream);
                    }
                    db.StringSet($"ASRResult-{task}", response ?? string.Empty);
                } catch (Exception ex) {
                    logger.LogError(ex, "ASR task {Task} failed", task);
                    db.StringSet($"ASRResult-{task}", string.Empty);
                }
            }
        }

        private static ASRTaskRequest ParseRequest(string payload) {
            if (!string.IsNullOrWhiteSpace(payload) && payload.TrimStart().StartsWith('{')) {
                try {
                    var request = JsonSerializer.Deserialize<ASRTaskRequest>(payload);
                    if (request != null && !string.IsNullOrWhiteSpace(request.Path)) {
                        return request;
                    }
                } catch (JsonException) {
                    // Fall through to the legacy plain path payload.
                }
            }
            return new ASRTaskRequest { Path = payload };
        }
        public static void Startup(string[] args) {
            Process(args).Wait();
        }
    }
}
