using UnityEditor;

/// <summary>Mystic > Play as Mystic PNG: when ticked, pressing Play runs the PNGtuber app instead of Mystic.</summary>
public static class MysticPngPlay
{
    const string Menu = "Mystic/Play as Mystic PNG";

    [MenuItem(Menu)]
    static void Toggle() => EditorPrefs.SetBool(Mystic.Edition.PlayAsPngPref, !EditorPrefs.GetBool(Mystic.Edition.PlayAsPngPref));

    [MenuItem(Menu, true)]
    static bool Validate()
    {
        UnityEditor.Menu.SetChecked(Menu, EditorPrefs.GetBool(Mystic.Edition.PlayAsPngPref));
        return !EditorApplication.isPlayingOrWillChangePlaymode;
    }
}
