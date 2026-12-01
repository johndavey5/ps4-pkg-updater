namespace PS4PkgUpdater.Core;

/// <summary>
/// Bits of the PS4 param.sfo "ATTRIBUTE" field that this app cares about.
/// Bit positions match LibOrbisPkg's SfoData.AttributeNames table (sourced from psdevwiki).
/// </summary>
[Flags]
public enum SfoAttributes : uint
{
    None = 0,
    SupportsPsVr = 1u << 14,       // 0x00004000
    SupportsNeoMode = 1u << 23,    // 0x00800000  "The application supports NEO mode (PS4 Pro)"
    RequiresPsVr = 1u << 26,       // 0x04000000
    SupportsHdr = 1u << 29,        // 0x20000000
}
