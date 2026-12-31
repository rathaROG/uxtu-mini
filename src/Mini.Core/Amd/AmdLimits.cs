namespace UxtuMini.Core.Amd;

internal static class AmdLimits
{
    // The part before the descriptive suffix is the whole SKU, including AI,
    // HX, MAX+, PRO and G/GE. Fixed word counts conflate mobile and desktop parts.
    internal static string? ReadSku(string brand)
    {
        string[] tokens = brand.ToUpperInvariant().Replace("RYZEN(TM)", "RYZEN").Replace("RYZEN™", "RYZEN")
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int start = Array.IndexOf(tokens, "RYZEN") + 1;
        if (start == 0 || start >= tokens.Length) return null;
        int end = start;
        while (end < tokens.Length)
        {
            string token = tokens[end];
            if (token is "WITH" or "W/" or "RADEON" or "PROCESSOR" or "MICROSOFT" ||
                token.EndsWith("-CORE", StringComparison.Ordinal)) break;
            end++;
        }
        if (end == start) return null;
        var sku = string.Join(' ', tokens, start, end - start);
        return sku == "9 9950X3D2 DUAL EDITION" ? "9 9950X3D2" : sku;
    }

    // Distinguish AMD's explicit "No" from a missing product-level confirmation.
    // In particular, PBO support alone does not establish Curve Optimizer support.
    private static string? CurveRestriction(string sku)
    {
        if (sku is "7 7840HS" or "7 7840U" or "5 7640HS" or "5 7640U" or "5 7540U" or "5 7545U" or
            "3 7440U" or "7 7445HS" or "7 8845HS" or "7 8840U" or "7 8840HS" or "5 8645HS" or
            "5 8640U" or "5 8640HS" or "7 8745HS" or "5 8540U" or "3 8440U" or "5 126" or "7 156" or
            "3 205" or "3 210" or "5 216" or "5 220" or "5 224" or "5 225" or "5 230" or "5 240" or
            "7 217" or "7 249" or "7 250" or "7 253" or "7 260" or "5 439" or "7 449" or
            "AI 5 330" or "AI 5 340" or "AI 7 345" or "AI 7 350" or
            "AI 5 430" or "AI 5 435" or "AI 7 445" or "AI 7 450")
            return "AMD lists Curve Optimizer as unsupported for this model.";
        if (sku.Contains(" PRO ", StringComparison.Ordinal) || sku == "AI 7 449")
            return "Curve Optimizer is unavailable for this model in Mini.";
        return null;
    }

    private static AmdSkuTable.Entry? Lookup(AmdFamily family, string? sku) =>
        sku != null && AmdSkuTable.Entries.TryGetValue(sku, out var entry) && entry.Matches(family)
            ? entry : null;

    // Only pass platform limits from a validated firmware reader. The first
    // release has no such reader. OEM firmware may impose a tighter ceiling.
    internal static ControlRange Thermal(AmdPlatform platform, string brand, int? firmwareLimit = null) =>
        ThermalRange(platform, Lookup(platform.Family, ReadSku(brand))?.Celsius, firmwareLimit);

    private static ControlRange ThermalRange(AmdPlatform platform, int? stock, int? firmwareLimit = null)
    {
        if (stock is null && firmwareLimit is null)
            return ControlRange.Disabled("No documented CPU temperature limit for this model.");
        int cap = Math.Min(platform.Desktop ? 95 : 105, Math.Min(stock ?? int.MaxValue, firmwareLimit ?? int.MaxValue));
        return cap < 60 ? ControlRange.Disabled("Platform limit below 60 °C.") : new(60, cap);
    }

    internal static Capabilities Describe(AmdPlatform? platform, string brand, string? error = null)
    {
        var cache = ControlRange.Disabled("No separate AMD cache offset.");
        if (platform is null)
        {
            var unsupported = ControlRange.Disabled("Unrecognized CPU. Monitoring only.");
            return new("Unknown AMD CPU", unsupported, cache, unsupported);
        }

        // Signed steps are the upstream UI envelope, not a stability guarantee.
        // https://www.amd.com/en/resources/support-articles/release-notes/amd-ryzen--master-release-notes--2-10-2-2367-.html
        var sku = ReadSku(brand);
        var product = Lookup(platform.Family, sku);
        var curve = platform.Curve switch
        {
            null => ControlRange.Disabled("No unambiguous all-core curve command for this CPU."),
            _ when product == null || sku == null => ControlRange.Disabled("No confirmed curve control for this model."),
            // These Zen 2 families share Cezanne's upstream opcode without confirmed Curve Optimizer support.
            _ when platform.Family is AmdFamily.Renoir or AmdFamily.Lucienne =>
                ControlRange.Disabled("Curve Optimizer is unavailable on Zen 2 in Mini."),
            _ when CurveRestriction(sku) is string reason => ControlRange.Disabled(reason),
            _ => new ControlRange(-50, 0)
        };
        var thermal = ThermalRange(platform, product?.Celsius);
        if (error is not null)
        {
            if (curve.Available) curve = ControlRange.Disabled(error);
            if (thermal.Available) thermal = ControlRange.Disabled(error);
        }
        return new(platform.Family.ToString(), curve, cache, thermal);
    }
}
