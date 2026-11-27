namespace Mystic
{
    /// <summary>
    /// Which edition this copy of Mystic is. Mystic > Build adds MYSTIC_EDITION_3D or MYSTIC_EDITION_2D to the player;
    /// without either (the combined build, and Play in the editor) the start screen asks, if the Cubism SDK is there.
    /// Names and version numbers of the editions are in installer/editions.json.
    /// </summary>
    public static class Edition
    {
#if MYSTIC_EDITION_3D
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
