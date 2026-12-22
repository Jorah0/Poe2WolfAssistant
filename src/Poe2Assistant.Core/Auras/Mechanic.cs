namespace Poe2Assistant.Core.Auras;

/// <summary>Where an aura's trigger comes from. <see cref="None"/>: nothing the app can see tracks it.</summary>
public enum AuraSource { Screen, Log, Build, None }

/// <summary>How urgent a shown aura is: sets its border colour and its place in the group.</summary>
public enum AuraSeverity { Info, Warning, Danger }

/// <summary>
/// One game mechanic in the aura catalogue. <paramref name="Icon"/> is a poe2wiki file name
/// (e.g. "Ignited status icon.png"); <paramref name="Untrackable"/> says why when <paramref name="Source"/> is None.
/// </summary>
public sealed record Mechanic(string Id, string Name, string Category, AuraSource Source, string Summary, bool DefaultOn,
    string? Untrackable = null, string? Icon = null);
