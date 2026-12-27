using Godot;

namespace Bounty;

/// The secret that servers recognize this player by. Whoever has the file counts as this player.
public static class Identity
{
    const string File = "user://player.id";
    const int Size = 32;

    /// Null if it can be neither read nor kept.
    public static byte[]? Load()
    {
        if (Godot.FileAccess.FileExists(File))
        {
            byte[] known = Godot.FileAccess.GetFileAsBytes(File);
            if (known.Length == Size) return known;
        }
        byte[] made = System.Security.Cryptography.RandomNumberGenerator.GetBytes(Size);
        using var f = Godot.FileAccess.Open(File, Godot.FileAccess.ModeFlags.Write);
        return f != null && f.StoreBuffer(made) ? made : null;
    }
}
