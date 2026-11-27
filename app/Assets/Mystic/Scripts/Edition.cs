namespace Mystic
{
    /// <summary>
    /// Which edition this copy of Mystic is. Mystic > Build adds MYSTIC_EDITION_3D or MYSTIC_EDITION_2D to the player;
    /// without either (the combined build, and Play in the editor) both sides are there and the start screen asks.
    /// Names and version numbers of the editions are in installer/editions.json.
    /// </summary>
    public static class Edition
    {
#if MYSTIC_EDITION_3D
        public static readonly bool Has3D = true, Has2D = false;
#elif MYSTIC_EDITION_2D
        public static readonly bool Has3D = false, Has2D = true;
#else
        public static readonly bool Has3D = true, Has2D = true;
#endif
        /// <summary>Only an edition with both sides has something to ask at startup.</summary>
        public static bool HasStartScreen => Has3D && Has2D;
    }
}
