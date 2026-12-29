using System;
using System.Threading.Tasks;
using TelegramSearchBot.Service.Common;

namespace TelegramSearchBot.Service.AI.ASR
{
    /// <summary>
    /// ASR engine names and configuration keys. Settings live in the app configuration table so the
    /// long-running ASR subprocess picks up switches immediately on its next task.
    /// </summary>
    public static class ASREngine
    {
        public const string Whisper = "Whisper";
        public const string TinyASR = "TinyASR";

        public const string EngineConfigKey = "ASR:Engine";
        public const string TinyASRModelConfigKey = "ASR:TinyASRModel";
        public const string TinyASRLanguageConfigKey = "ASR:TinyASRLanguage";
        public const string DefaultTinyASRModel = "zh";
        public const string DefaultTinyASRLanguage = "zh";

        public static string Normalize(string engine)
        {
            if (string.Equals(engine?.Trim(), TinyASR, StringComparison.OrdinalIgnoreCase))
            {
                return TinyASR;
            }
            return Whisper;
        }

        public static async Task<string> GetConfiguredEngineAsync(IAppConfigurationService configuration)
        {
            if (configuration == null)
            {
                return Whisper;
            }
            return Normalize(await configuration.GetConfigurationValueAsync(EngineConfigKey));
        }

        public static async Task<string> GetTinyASRModelAsync(IAppConfigurationService configuration)
        {
            var value = configuration == null ? null : await configuration.GetConfigurationValueAsync(TinyASRModelConfigKey);
            return string.IsNullOrWhiteSpace(value) ? DefaultTinyASRModel : value.Trim();
        }

        public static async Task<string> GetTinyASRLanguageAsync(IAppConfigurationService configuration)
        {
            var value = configuration == null ? null : await configuration.GetConfigurationValueAsync(TinyASRLanguageConfigKey);
            return string.IsNullOrWhiteSpace(value) ? DefaultTinyASRLanguage : value.Trim();
        }
    }

    public sealed class ASRTaskRequest
    {
        public string Path { get; set; } = string.Empty;
        public string Engine { get; set; } = ASREngine.Whisper;
        public string TinyASRModel { get; set; } = ASREngine.DefaultTinyASRModel;
        public string TinyASRLanguage { get; set; } = ASREngine.DefaultTinyASRLanguage;
    }
}
