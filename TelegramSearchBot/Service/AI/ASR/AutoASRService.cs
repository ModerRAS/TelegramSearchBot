using System.Text.Json;
using System.Threading.Tasks;
using StackExchange.Redis;
using TelegramSearchBot.Attributes;
using TelegramSearchBot.Interface.AI.ASR;
using TelegramSearchBot.Service.Abstract;
using TelegramSearchBot.Service.Common;

namespace TelegramSearchBot.Service.AI.ASR {
    [Injectable(Microsoft.Extensions.DependencyInjection.ServiceLifetime.Singleton)]
    public class AutoASRService : SubProcessService, IAutoASRService {


        public new string ServiceName => "AutoASRService";
        private readonly IAppConfigurationService configuration;

        public AutoASRService(IConnectionMultiplexer connectionMultiplexer, IAppConfigurationService configuration) : base(connectionMultiplexer) {
            this.configuration = configuration;
            ForkName = "ASR";
        }

        /// <summary>
        /// 按理说是进来文件出去字符的
        /// </summary>
        /// <param name="path"></param>
        /// <returns></returns>
        public async Task<string> ExecuteAsync(string path) {
            var request = new ASRTaskRequest {
                Path = path,
                Engine = await ASREngine.GetConfiguredEngineAsync(configuration),
                TinyASRModel = await ASREngine.GetTinyASRModelAsync(configuration),
                TinyASRLanguage = await ASREngine.GetTinyASRLanguageAsync(configuration),
            };
            return await RunRpc(JsonSerializer.Serialize(request));
        }
    }
}
