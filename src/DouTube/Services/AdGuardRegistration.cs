namespace DouTube.Services;

// Older releases always checked the engine at startup, so a missing completion
// field on an existing installation is treated as a completed first run.
public sealed record AdGuardRegistration(string Id, string Folder, bool FirstRunComplete = true);
