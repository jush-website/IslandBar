using System;
using System.Linq;
using System.Text.Json;
using IslandBar.Services;
using Xunit;

namespace IslandBar.Tests
{
    /// <summary>AI 額度：各家回傳的格式</summary>
    public class QuotaTests
    {
        private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement;

        [Fact]
        public void Claude_新格式()
        {
            var w = QuotaService.LiveClaudeWindows(J(@"{""limits"":[
                {""kind"":""session"",""percent"":12.5,""resets_at"":""2026-01-10T05:00:00Z""},
                {""kind"":""weekly_all"",""percent"":""40""},
                {""kind"":""weekly_scoped"",""percent"":7,""scope"":{""model"":{""display_name"":""Opus""}}},
                {""kind"":""weekly_scoped"",""percent"":1,""scope"":null},
                null]}"));
            Assert.Equal(new[] { "5 小時額度", "每週 · 所有模型", "每週 · Opus", "每週 · 特定模型" }, w.Select(x => x.Label));
            Assert.Equal(12.5, w[0].UsedPercent);
            Assert.Equal(40, w[1].UsedPercent);
            Assert.Equal(new DateTimeOffset(2026, 1, 10, 5, 0, 0, TimeSpan.Zero), w[0].ResetsAt);
        }

        [Fact]
        public void Claude_舊格式()
        {
            var w = QuotaService.LiveClaudeWindows(J(@"{""five_hour"":{""utilization"":3,""resets_at"":1767934800},""seven_day"":{""utilization"":9},""seven_day_opus"":null}"));
            Assert.Equal(new[] { "5 小時額度", "7 天額度" }, w.Select(x => x.Label));
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1767934800), w[0].ResetsAt);
        }

        [Theory]
        [InlineData(@"{""used_percent"":31,""limit_window_seconds"":18000,""reset_at"":1767934800}", true, "5 小時額度")]
        [InlineData(@"{""used_percent"":31,""limit_window_seconds"":604800,""reset_at"":1767934800}", true, "每週 · 所有模型")]
        [InlineData(@"{""used_percent"":31,""window_minutes"":300,""resets_at"":1767934800000}", false, "5 小時額度")]   // 毫秒也看得懂
        [InlineData(@"{""used_percent"":31,""window_minutes"":43200,""resets_at"":1767934800}", false, "30 天額度")]
        [InlineData(@"{""used_percent"":31,""resets_at"":1767934800}", false, "主要額度")]
        public void Codex(string json, bool wham, string label)
        {
            var w = QuotaService.CodexWindow("primary", J(json), wham);
            Assert.Equal(label, w.Label);
            Assert.Equal(31, w.UsedPercent);
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1767934800), w.ResetsAt);
        }

        [Fact]
        public void Antigravity_新格式_分組額度()
        {
            var w = QuotaService.ParseAntigravity(@"{""response"":{""groups"":[
                {""displayName"":""Gemini models"",""buckets"":[
                    {""bucketId"":""weekly"",""remaining"":{""remainingFraction"":0.25}},
                    {""bucketId"":""5h"",""remaining"":{""case"":""remainingFraction"",""value"":0.9}}]},
                {""displayName"":""Claude and GPT models"",""buckets"":[
                    {""bucketId"":""5h"",""remaining"":{}},
                    {""bucketId"":""weekly"",""disabled"":true,""remaining"":{""remainingFraction"":1}}]}]}}");
            Assert.Equal(new[] { "Gemini 5h", "Gemini 週", "Claude/GPT 5h" }, w.Select(x => x.Label));
            Assert.Equal(new double?[] { 10, 75, 100 }, w.Select(x => x.UsedPercent));   // 有 remaining 但沒有數字＝用完
        }

        [Fact]
        public void Antigravity_舊格式_同模型合併取用最多的()
        {
            var w = QuotaService.ParseAntigravity(@"{""userStatus"":{""cascadeModelConfigData"":{""clientModelConfigs"":[
                {""label"":""Gemini 3 Pro (High)"",""quotaInfo"":{""remainingFraction"":0.8}},
                {""label"":""Gemini 3 Pro (Low)"",""quotaInfo"":{""remainingFraction"":0.5}},
                {""label"":""Claude Opus"",""quotaInfo"":{}},
                {""label"":"""",""quotaInfo"":{}},
                {""label"":""沒有額度資訊""}]}}}");
            Assert.Equal(new[] { "Claude Opus", "Gemini 3 Pro" }, w.Select(x => x.Label));
            Assert.Equal(new double?[] { 100, 50 }, w.Select(x => x.UsedPercent));
        }

        [Theory]
        [InlineData("{}")]
        [InlineData("[]")]
        [InlineData(@"{""userStatus"":{}}")]
        [InlineData(@"{""response"":{""groups"":{}}}")]
        public void Antigravity_沒有額度就是空的(string json) => Assert.Empty(QuotaService.ParseAntigravity(json));

        [Fact]
        public void 畫面上的文字()
        {
            var snap = new QuotaSnapshot();
            snap.Providers.Add(new ProviderUsage { Id = "claude", Name = "Claude", Installed = true, Available = true, Windows = { new QuotaWindow { Label = "每週 · 所有模型", UsedPercent = 41.6 }, new QuotaWindow { Label = "5 小時額度", UsedPercent = null } } });
            snap.Providers.Add(new ProviderUsage { Id = "codex", Name = "Codex", Installed = false });
            snap.Providers.Add(new ProviderUsage { Id = "antigravity", Name = "Antigravity", Installed = true, Available = false, Message = "沒開" });
            var items = QuotaService.BuildItems(snap);
            Assert.Equal(new[] { "Claude 週", "Claude 5小時", "Antigravity" }, items.Select(i => i.Label));
            Assert.Equal(new[] { "42%", "—", "—" }, items.Select(i => i.Text));
        }

        [Fact]
        public void 憑證檔格式()
        {
            var c = QuotaService.ParseClaudeCredJson("\uFEFF{\"claudeAiOauth\":{\"accessToken\":\"測試用\",\"expiresAt\":1767934800000}}\0", out string keys);
            Assert.Equal("測試用", c.Token);
            Assert.Equal("claudeAiOauth", keys);
            Assert.Null(QuotaService.ParseClaudeCredJson("{\"claudeAiOauth\":{\"accessToken\":\"\"}}", out _));   // 登出後留下的空檔
            Assert.Null(QuotaService.ParseClaudeCredJson("[]", out _));
        }
    }
}
