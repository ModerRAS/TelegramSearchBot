using System.Linq;
using TelegramSearchBot.Helper;
using Xunit;

namespace TelegramSearchBot.Test.Helper {
    public class BiliHelperTests {
        // --- B站短链识别 ---

        [Theory]
        [InlineData("https://bili2233.cn/a1B2c3D")]
        [InlineData("http://bili2233.cn/a1B2c3D")]
        [InlineData("bili2233.cn/a1B2c3D")]
        [InlineData("https://b23.tv/a1B2c3D")]
        [InlineData("b23.tv/a1B2c3D")]
        [InlineData("https://bili22.cn/a1B2c3D")]
        [InlineData("https://bili23.cn/a1B2c3D")]
        [InlineData("https://bili33.cn/a1B2c3D")]
        [InlineData("https://BILI2233.CN/a1B2c3D")]
        public void BiliUrlParseRegex_MatchesBilibiliShortUrl(string url) {
            var match = BiliHelper.BiliUrlParseRegex.Match(url);
            Assert.True(match.Success, $"短链未匹配: {url}");
            Assert.Equal("a1B2c3D", match.Groups["shortid"].Value);
            Assert.True(BiliHelper.IsShortUrl(url), $"IsShortUrl 未识别短链: {url}");
        }

        [Fact]
        public void BiliUrlParseRegex_MatchesShortUrlInSharedMessageText() {
            var text = "【示例分享标题-哔哩哔哩】 https://bili2233.cn/a1B2c3D";

            var match = BiliHelper.BiliUrlParseRegex.Match(text);

            Assert.True(match.Success);
            Assert.Equal("bili2233.cn/a1B2c3D", match.Value);
            Assert.Equal("a1B2c3D", match.Groups["shortid"].Value);
            Assert.True(BiliHelper.IsShortUrl(match.Value));
        }

        [Theory]
        [InlineData("https://www.bilibili.com/video/BV1aa4y1Z7c9")]
        [InlineData("https://www.bilibili.com/video/BV1aa4y1Z7c9?p=1&unique_k=a1B2c3D")]
        [InlineData("https://example.com/b23.tv/abc")]
        [InlineData("https://b23.tv.example.com/abc")]
        [InlineData("https://notb23.tv/abc")]
        [InlineData("https://t.bilibili.com/123456")]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("not a url")]
        public void IsShortUrl_ReturnsFalseForNonShortHosts(string url) {
            Assert.False(BiliHelper.IsShortUrl(url));
        }

        [Fact]
        public void IsShortUrl_ReturnsFalseForNull() {
            // ProcessUrlHandler 会把解析失败的 null 结果直接交给 IsShortUrl 判断，必须不能抛异常。
            Assert.False(BiliHelper.IsShortUrl(null));
        }

        // --- 长链接解析不受短链支持影响 ---

        [Theory]
        [InlineData("https://www.bilibili.com/video/BV1aa4y1Z7c9?share_source=COPY", "BV1aa4y1Z7c9", "", "")]
        [InlineData("https://www.bilibili.com/video/av170001", "", "170001", "")]
        [InlineData("https://www.bilibili.com/video/BV1aa4y1Z7c9?p=3", "BV1aa4y1Z7c9", "", "3")]
        [InlineData("https://www.bilibili.com/bangumi/play/ep123456", "", "", "ep:123456")]
        [InlineData("https://www.bilibili.com/bangumi/play/ss654321", "", "", "ss:654321")]
        public void BiliUrlParseRegex_StillMatchesLongUrls(string url, string expectedBvid, string expectedAid, string expectedEpisode) {
            var match = BiliHelper.BiliUrlParseRegex.Match(url);

            Assert.True(match.Success, $"长链接未匹配: {url}");
            Assert.Equal(expectedBvid, match.Groups["bvid"].Value);
            Assert.Equal(expectedAid, match.Groups["aid"].Value);

            var expectedEpOrSs = expectedEpisode switch {
                "" => string.Empty,
                _ when expectedEpisode.StartsWith("ep:") => expectedEpisode.Substring(3),
                _ => string.Empty
            };
            var expectedSs = expectedEpisode.StartsWith("ss:") ? expectedEpisode.Substring(3) : string.Empty;
            Assert.Equal(expectedEpOrSs, match.Groups["epid"].Value);
            Assert.Equal(expectedSs, match.Groups["ssid"].Value);
        }

        [Fact]
        public void BiliOpusUrlRegex_StillMatchesSpaceDynamicUrl() {
            var match = BiliHelper.BiliOpusUrlRegex.Match("https://space.bilibili.com/123456/dynamic/789012345678901234");

            Assert.True(match.Success);
            Assert.Equal("789012345678901234", match.Groups[1].Value);
        }
    }
}
