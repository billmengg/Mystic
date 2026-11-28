namespace Mystic
{
    /// <summary>
    /// Which edition this copy of Mystic is. Mystic > Build adds MYSTIC_EDITION_3D, _2D or _PNG to the player;
    /// without one (the combined build, and Play in the editor) the start screen asks, if the Cubism SDK is there.
    /// Mystic PNG is its own app (see PngBootstrap) and is never part of the combined build.
    /// Names and version numbers of the editions are in installer/editions.json.
    /// </summary>
    public static class Edition
    {
        /// <summary>Editor setting behind Mystic > Play as Mystic PNG.</summary>
        public const string PlayAsPngPref = "Mystic.PlayAsPng";

#if MYSTIC_EDITION_PNG
        public static bool IsPng => true;
#elif UNITY_EDITOR
        public static bool IsPng => UnityEditor.EditorPrefs.GetBool(PlayAsPngPref);
#else
        public static bool IsPng => false;
#endif

#if MYSTIC_EDITION_PNG
        public static readonly bool Has3D = false, Has2D = false;
#elif MYSTIC_EDITION_3D
        public static readonly bool Has3D = true, Has2D = false;
#elif MYSTIC_EDITION_2D
        public static readonly bool Has3D = false, Has2D = true;
#else
        public static readonly bool Has3D = true;
        // The 2D side is the Cubism SDK; without it in the project there is nothing to offer.
        public static readonly bool Has2D = Live2DHostFactory.SdkPresent;
#endif
        /// <summary>Only an edition with both sides has something to ask at startup.</summary>
        public static bool HasStartScreen => Has3D && Has2D;
    }
}
