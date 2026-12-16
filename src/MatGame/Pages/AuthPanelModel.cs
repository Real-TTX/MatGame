namespace MatGame.Pages;

/// <summary>What the sign-in panel of the portal shows (Shared/_AuthPanel.cshtml). <see cref="MatCloud"/>: the sign-in with a MatCloud account is on.</summary>
public sealed record AuthPanelModel(bool CanRegister, bool Guests, bool FirstRun, bool IdentityEnabled, string? ReturnUrl, string Tab, bool Closable = true, bool MatCloud = false);
