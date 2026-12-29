using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.ReplyMarkups;
using TelegramSearchBot.Common;
using TelegramSearchBot.Interface.Controller;
using TelegramSearchBot.Model;
using TelegramSearchBot.Service.AI.ASR;
using TelegramSearchBot.Service.Common;

namespace TelegramSearchBot.Controller.Manage
{
    /// <summary>
    /// Admin command /asr to switch the ASR engine (Whisper / TinyASR) at runtime.
    /// The value is stored in app configuration and read by AutoASRService for every task.
    /// </summary>
    public class ASRConfigController : IOnUpdate
    {
        private const string CallbackPrefix = "asr:engine:";
        private readonly ITelegramBotClient botClient;
        private readonly IAppConfigurationService configuration;
        private readonly ILogger<ASRConfigController> logger;

        public ASRConfigController(ITelegramBotClient botClient, IAppConfigurationService configuration, ILogger<ASRConfigController> logger)
        {
            this.botClient = botClient;
            this.configuration = configuration;
            this.logger = logger;
        }

        public List<Type> Dependencies => new();

        public async Task ExecuteAsync(PipelineContext p)
        {
            var update = p.Update;
            if (update?.CallbackQuery != null)
            {
                await HandleCallbackAsync(update.CallbackQuery);
                return;
            }
            var message = update?.Message;
            if (message == null || message.From?.Id != Env.AdminId)
            {
                return;
            }
            var text = message.Text ?? message.Caption;
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }
            var command = text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var head = command[0].Split('@')[0];
            if (!head.Equals("/asr", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (command.Length == 1 || command[1].Equals("status", StringComparison.OrdinalIgnoreCase))
            {
                await SendStatusAsync(message.Chat.Id, message.MessageId);
                return;
            }

            var action = command[1].ToLowerInvariant();
            if (action == "whisper" || action == "tinyasr")
            {
                await configuration.SetConfigurationValueAsync(
                    ASREngine.EngineConfigKey,
                    action == "tinyasr" ? ASREngine.TinyASR : ASREngine.Whisper);
                await SendStatusAsync(message.Chat.Id, message.MessageId);
                return;
            }
            if (action == "model" && command.Length >= 4)
            {
                var model = command[2].Trim();
                var language = command[3].Trim();
                if (!IsValidToken(model) || !IsValidToken(language))
                {
                    await botClient.SendMessage(
                        chatId: message.Chat.Id,
                        text: "模型名和语言代码只能包含字母、数字、下划线和连字符，例如 /asr model zh zh",
                        replyParameters: new ReplyParameters { MessageId = message.MessageId });
                    return;
                }
                await configuration.SetConfigurationValueAsync(ASREngine.TinyASRModelConfigKey, command[2]);
                await configuration.SetConfigurationValueAsync(ASREngine.TinyASRLanguageConfigKey, command[3]);
                await SendStatusAsync(message.Chat.Id, message.MessageId, $"已设置 TinyASR 模型为 {command[2]}，语言为 {command[3]}");
                return;
            }
            if (action == "lang" && command.Length >= 3)
            {
                var language = command[2].Trim();
                if (!IsValidToken(language))
                {
                    await botClient.SendMessage(
                        chatId: message.Chat.Id,
                        text: "语言代码只能包含字母、数字、下划线和连字符，例如 /asr lang zh",
                        replyParameters: new ReplyParameters { MessageId = message.MessageId });
                    return;
                }
                await configuration.SetConfigurationValueAsync(ASREngine.TinyASRLanguageConfigKey, command[2]);
                await SendStatusAsync(message.Chat.Id, message.MessageId, $"已设置 TinyASR 语言为 {command[2]}");
                return;
            }
            if (action == "help")
            {
                await botClient.SendMessage(
                    chatId: message.Chat.Id,
                    text: "用法：\n/asr - 查看当前 ASR 引擎并切换\n/asr whisper - 使用 Whisper\n/asr tinyasr - 使用 TinyASR\n/asr model <模型名> <语言> - 设置 TinyASR 模型（默认 zh zh）\n/asr lang <语言> - 设置 TinyASR 语言\nTinyASR 模型来自 huggingface.co/TelegramMessenger/TinyASR，首次使用会自动下载。",
                    replyParameters: new ReplyParameters { MessageId = message.MessageId });
                return;
            }
            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "未知参数，使用 /asr help 查看用法。",
                replyParameters: new ReplyParameters { MessageId = message.MessageId });
        }

        private async Task HandleCallbackAsync(CallbackQuery callback)
        {
            if (callback.From?.Id != Env.AdminId || string.IsNullOrWhiteSpace(callback.Data) ||
                !callback.Data.StartsWith(CallbackPrefix, StringComparison.Ordinal))
            {
                return;
            }
            var engine = ASREngine.Normalize(callback.Data.Substring(CallbackPrefix.Length));
            await configuration.SetConfigurationValueAsync(ASREngine.EngineConfigKey, engine);
            await botClient.AnswerCallbackQuery(callback.Id, $"已切换为 {engine}");
            if (callback.Message != null)
            {
                await botClient.EditMessageText(
                    chatId: callback.Message.Chat.Id,
                    messageId: callback.Message.MessageId,
                    text: await BuildStatusTextAsync($"已切换为 {engine}"),
                    replyMarkup: BuildKeyboard());
            }
        }

        private async Task SendStatusAsync(long chatId, int messageId, string prefix = null)
        {
            await botClient.SendMessage(
                chatId: chatId,
                text: await BuildStatusTextAsync(prefix),
                replyParameters: new ReplyParameters { MessageId = messageId },
                replyMarkup: BuildKeyboard());
        }

        private async Task<string> BuildStatusTextAsync(string prefix = null)
        {
            var engine = await ASREngine.GetConfiguredEngineAsync(configuration);
            var model = await ASREngine.GetTinyASRModelAsync(configuration);
            var language = await ASREngine.GetTinyASRLanguageAsync(configuration);
            var lines = new List<string>();
            if (!string.IsNullOrWhiteSpace(prefix))
            {
                lines.Add(prefix);
            }
            lines.Add($"当前 ASR 引擎：{engine}");
            lines.Add($"TinyASR 模型：{model} / 语言：{language}");
            lines.Add("点击下方按钮切换引擎：");
            return string.Join("\n", lines);
        }

        private static InlineKeyboardMarkup BuildKeyboard()
        {
            return new InlineKeyboardMarkup(new[]
            {
                new[]
                {
                    InlineKeyboardButton.WithCallbackData("Whisper", CallbackPrefix + ASREngine.Whisper),
                    InlineKeyboardButton.WithCallbackData("TinyASR", CallbackPrefix + ASREngine.TinyASR),
                }
            });
        }

        private static bool IsValidToken(string value) =>
            !string.IsNullOrWhiteSpace(value) && Regex.IsMatch(value, "^[A-Za-z0-9_-]+$");
    }
}
