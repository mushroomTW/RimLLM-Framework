#nullable enable
using System.Collections.Generic;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using RimLLM_Framework.Mod;

namespace RimLLM_Framework.Tests.Mod.UI;

[TestFixture]
public class SettingsGuardTests
{
    [TestCase(null, "")]
    [TestCase("", "")]
    [TestCase("   \r\n\t  ", "")]
    [TestCase("  AIzaSy1234567890  ", "AIzaSy1234567890")]
    [TestCase("AIzaSy1234\r\n567890", "AIzaSy1234567890")]
    [TestCase("\"sk-proj-abc123\"", "sk-proj-abc123")]
    [TestCase("'sk-proj-abc123'", "sk-proj-abc123")]
    [TestCase("Bearer sk-proj-abc123", "sk-proj-abc123")]
    [TestCase("  bearer   sk-proj-abc123\n", "sk-proj-abc123")]
    [TestCase("\"Bearer AIzaSyTestKey\"", "AIzaSyTestKey")]
    public void SanitizeApiKeyStripsWhitespaceQuotesNewlinesAndBearer(string? raw, string expected)
    {
        ClassicAssert.AreEqual(expected, SettingsGuard.SanitizeApiKey(raw));
    }

    [TestCase(null, "")]
    [TestCase("", "")]
    [TestCase("  http://localhost:11434/v1 \r\n", "http://localhost:11434/v1")]
    [TestCase("https://api.example.com/\nv1", "https://api.example.com/v1")]
    public void SanitizeEndpointUrlStripsWhitespaceAndNewlines(string? raw, string expected)
    {
        ClassicAssert.AreEqual(expected, SettingsGuard.SanitizeEndpointUrl(raw));
    }

    [Test]
    public void ValidateEndpointUrlTreatsEmptyAsValid()
    {
        ClassicAssert.AreEqual(EndpointValidation.Valid, SettingsGuard.ValidateEndpointUrl(""));
        ClassicAssert.AreEqual(EndpointValidation.Valid, SettingsGuard.ValidateEndpointUrl("   "));
        ClassicAssert.IsFalse(SettingsGuard.TryGetEndpointErrorKey("", out string? errorKey));
        ClassicAssert.IsNull(errorKey);
    }

    [Test]
    public void ValidateEndpointUrlClassifiesUrlsAndMapsMessageKeys()
    {
        ClassicAssert.AreEqual(EndpointValidation.Valid, SettingsGuard.ValidateEndpointUrl("http://localhost:11434/v1"));
        ClassicAssert.AreEqual(EndpointValidation.Valid, SettingsGuard.ValidateEndpointUrl("https://api.openai.com/v1"));
        ClassicAssert.AreEqual(EndpointValidation.Valid, SettingsGuard.ValidateEndpointUrl("https://127.0.0.1:8080/v1"));
        ClassicAssert.IsFalse(SettingsGuard.TryGetEndpointErrorKey("https://api.openai.com/v1", out _));

        ClassicAssert.AreEqual(EndpointValidation.MissingScheme, SettingsGuard.ValidateEndpointUrl("localhost:11434/v1"));
        ClassicAssert.AreEqual(EndpointValidation.MissingScheme, SettingsGuard.ValidateEndpointUrl("api.openai.com/v1"));
        ClassicAssert.AreEqual(EndpointValidation.MissingScheme, SettingsGuard.ValidateEndpointUrl("ftp://example.com/v1"));
        ClassicAssert.IsTrue(SettingsGuard.TryGetEndpointErrorKey("localhost:11434/v1", out string? missingKey));
        ClassicAssert.AreEqual("RimLLM_EndpointMissingSchemeWarn", missingKey);

        ClassicAssert.AreEqual(EndpointValidation.InvalidFormat, SettingsGuard.ValidateEndpointUrl("http://"));
        ClassicAssert.AreEqual(EndpointValidation.InvalidFormat, SettingsGuard.ValidateEndpointUrl("https://bad host/v1"));
        ClassicAssert.IsTrue(SettingsGuard.TryGetEndpointErrorKey("http://", out string? invalidKey));
        ClassicAssert.AreEqual("RimLLM_EndpointInvalidWarn", invalidKey);
    }

    [Test]
    public void HasDuplicateKeysDetectsExactAndWhitespaceNormalizedDuplicates()
    {
        ClassicAssert.IsFalse(SettingsGuard.HasDuplicateKeys(keys: null));
        ClassicAssert.IsFalse(SettingsGuard.HasDuplicateKeys(["key1"]));
        ClassicAssert.IsFalse(SettingsGuard.HasDuplicateKeys(["key1", "key2", ""]));
        ClassicAssert.IsTrue(SettingsGuard.HasDuplicateKeys(["key1", "key1"]));
        ClassicAssert.IsTrue(SettingsGuard.HasDuplicateKeys(["key1", "  Bearer key1\n"]));
        ClassicAssert.IsFalse(SettingsGuard.HasDuplicateKeys(["", "   "]));
    }

    [TestCase(ProviderIds.OpenAI, "AIzaSyAbcdef1234567890", "Google Gemini")]
    [TestCase(ProviderIds.Gemini, "AIzaSyAbcdef1234567890", null)]
    [TestCase("Google", "AIzaSyAbcdef1234567890", null)]
    [TestCase(ProviderIds.Gemini, "sk-or-v1-1234567890abcdef", "OpenRouter")]
    [TestCase(ProviderIds.OpenRouter, "sk-or-v1-1234567890abcdef", null)]
    [TestCase(ProviderIds.OpenAI, "gsk_1234567890abcdef", "Groq")]
    [TestCase(ProviderIds.Groq, "gsk_1234567890abcdef", null)]
    [TestCase(ProviderIds.OpenAI, "xai-1234567890abcdef", "Grok (xAI)")]
    [TestCase(ProviderIds.Grok, "xai-1234567890abcdef", null)]
    [TestCase(ProviderIds.OpenAI, "nvapi-1234567890abcdef", "NVIDIA")]
    [TestCase(ProviderIds.Nvidia, "nvapi-1234567890abcdef", null)]
    [TestCase(ProviderIds.Gemini, "sk-proj-1234567890abcdef", "OpenAI")]
    [TestCase(ProviderIds.OpenAI, "sk-proj-1234567890abcdef", null)]
    [TestCase(ProviderIds.OpenAI, "sk-ant-api03-1234567890", "Anthropic")]
    [TestCase(ProviderIds.OpenAICompatible, "AIzaSyAbcdef1234567890", null)]
    [TestCase("Ollama", "sk-proj-1234567890abcdef", null)]
    [TestCase("LocalAPI_OpenAI", "AIzaSyAbcdef1234567890", null)]
    [TestCase("LocalAPI_Ollama", "AIzaSyAbcdef1234567890", null)]
    [TestCase("Unsloth", "sk-or-v1-1234567890abcdef", null)]
    [TestCase("Local", "AIzaSyAbcdef1234567890", null)]
    [TestCase(ProviderIds.Player2, "sk-proj-1234567890abcdef", null)]
    [TestCase("TypeSafeAI", "sk-or-v1-1234567890abcdef", null)]
    [TestCase(ProviderIds.DeepSeek, "sk-generic-1234567890", null)]
    public void DetectMismatchedKeyProviderFlagsKnownCrossProviderPrefixes(string providerId, string key, string? expected)
    {
        ClassicAssert.AreEqual(expected, SettingsGuard.DetectMismatchedKeyProvider(providerId, key));
    }

    [Test]
    public void EvaluateFallbackEntryReportsDisabledMissingKeyAndReady()
    {
        ClassicAssert.AreEqual(
            FallbackEntryStatus.ProviderDisabled,
            SettingsGuard.EvaluateFallbackEntry("Gemini:gemini-2.5-flash", _ => false, _ => true, _ => true));

        ClassicAssert.AreEqual(
            FallbackEntryStatus.MissingApiKey,
            SettingsGuard.EvaluateFallbackEntry("Gemini:gemini-2.5-flash", _ => true, _ => true, _ => false));

        ClassicAssert.AreEqual(
            FallbackEntryStatus.Ready,
            SettingsGuard.EvaluateFallbackEntry("Gemini:gemini-2.5-flash", _ => true, _ => true, _ => true));

        ClassicAssert.AreEqual(
            FallbackEntryStatus.Ready,
            SettingsGuard.EvaluateFallbackEntry("OpenAICompatible:llama3", _ => true, _ => false, _ => false));
    }

    [Test]
    public void CountAndWouldBreakSetupIfDisabledTrackAffectedEntries()
    {
        var chain = new List<string> { "Gemini:gemini-2.5-flash", "Gemini:gemini-2.5-pro", "OpenAI:gpt-4o-mini" };

        ClassicAssert.AreEqual(2, SettingsGuard.CountFallbackEntriesForProvider(chain, ProviderIds.Gemini));
        ClassicAssert.AreEqual(1, SettingsGuard.CountFallbackEntriesForProvider(chain, ProviderIds.OpenAI));
        ClassicAssert.AreEqual(0, SettingsGuard.CountFallbackEntriesForProvider(chain, ProviderIds.DeepSeek));

        ClassicAssert.IsTrue(SettingsGuard.WouldBreakSetupIfDisabled(
            chain,
            ProviderIds.Gemini,
            id => id == ProviderIds.Gemini));

        ClassicAssert.IsFalse(SettingsGuard.WouldBreakSetupIfDisabled(
            chain,
            ProviderIds.Gemini,
            id => id == ProviderIds.Gemini || id == ProviderIds.OpenAI));
    }

    [Test]
    public void WouldBreakSetupIfEntryRemovedChecksRemainingUsableEntries()
    {
        var single = new List<string> { "Gemini:gemini-2.5-flash" };
        ClassicAssert.IsTrue(SettingsGuard.WouldBreakSetupIfEntryRemoved(single, 0, _ => false));

        var mixed = new List<string> { "Gemini:gemini-2.5-flash", "OpenAI:gpt-4o-mini" };
        ClassicAssert.IsTrue(SettingsGuard.WouldBreakSetupIfEntryRemoved(mixed, 0, e => e.StartsWith("Gemini:")));
        ClassicAssert.IsFalse(SettingsGuard.WouldBreakSetupIfEntryRemoved(mixed, 1, e => e.StartsWith("Gemini:")));
        ClassicAssert.IsFalse(SettingsGuard.WouldBreakSetupIfEntryRemoved(mixed, 0, _ => true));
    }

    [Test]
    public void IsPinnedModelInFallbackChainChecksPresenceAndAllowsNull()
    {
        var chain = new List<string> { "Gemini:gemini-2.5-flash", "OpenAI:gpt-4o-mini" };

        ClassicAssert.IsTrue(SettingsGuard.IsPinnedModelInFallbackChain(chain, pinnedModel: null));
        ClassicAssert.IsTrue(SettingsGuard.IsPinnedModelInFallbackChain(chain, ""));
        ClassicAssert.IsTrue(SettingsGuard.IsPinnedModelInFallbackChain(chain, "Gemini:gemini-2.5-flash"));
        ClassicAssert.IsFalse(SettingsGuard.IsPinnedModelInFallbackChain(chain, "DeepSeek:deepseek-chat"));
    }
}
