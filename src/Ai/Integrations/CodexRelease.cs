namespace Ai.Integrations;

/// <summary>
/// The pinned version of the Codex program that runs in the separate container (deploy/codex/Dockerfile carries the same version and the SHA-256 of the archives; a test compares them).
/// Ported from JulOS, where this record also described the download of the in-process variant; this app has only the container variant, so the download code is not here.
/// The hashes are the digests GitHub publishes for the files of release rust-v{Version}; version and hashes are replaced together.
/// </summary>
public static class CodexRelease
{
    public const string PinnedVersion = "0.171.0";
    public const string Sha256X64 = "01baa2e47809f8597be5b2f8abd4e4dfe3fb5bcb6e504c2fbaaad97056c15e8d";
    public const string Sha256Arm64 = "bcf50b836385e51bd2976ab2bbe92b1b08a1cbe37712eb8dbe378aa78d24871c";
}
