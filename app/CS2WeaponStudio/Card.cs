using Avalonia.Media;
using CS2WeaponStudio.Game;

namespace CS2WeaponStudio;

/// <summary>A card in the list: a skin, sticker, charm or agent.</summary>
public sealed class Card(object payload, string top, string name, string iconPath, string group, string search, IBrush rarity, string sub = "")
{
    public object Payload { get; } = payload;
    public Skin? Skin => Payload as Skin;
    public string Top { get; } = top;
    public string Name { get; } = name;
    public string IconPath { get; } = iconPath;
    public string Group { get; } = group;
    /// <summary>The second level in the sidebar: the weapon of a skin, the finish type of a sticker.</summary>
    public string Sub { get; } = sub;
    /// <summary>The third one: the event of a trophy ("trophies/26").</summary>
    public string Part { get; init; } = "";
    /// <summary>The group the second level stands in, below Misc ("set:chickens").</summary>
    public string Set { get; init; } = "";
    public string Search { get; } = search;
    public IBrush RarityBrush { get; } = rarity;
    public string FullName => Top.Length > 0 && Payload is Skin k ? k.FullName : Payload is Sticker s ? s.Name : Name;
}
