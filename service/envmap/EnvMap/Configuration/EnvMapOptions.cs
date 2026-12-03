namespace EnvMap.Configuration;

/// <summary>Settings bound from the <c>EnvMap</c> section (override with <c>EnvMap__MaxFileBytes=…</c>).</summary>
public sealed class EnvMapOptions
{
    public const string SectionName = "EnvMap";

    /// <summary>
    /// Largest map / document file one request may store (decoded bytes). 10 MB: the base64 body and the decoded copy
    /// must fit in the 100 MB managed heap of a csnode container together with other requests.
    /// </summary>
    public int MaxFileBytes { get; set; } = 10 * 1024 * 1024;
}
