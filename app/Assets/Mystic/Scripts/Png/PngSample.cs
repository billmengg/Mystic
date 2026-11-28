using UnityEngine;

namespace Mystic
{
    /// <summary>A simple built-in face, drawn in code, shown until you load your own pictures.</summary>
    public static class PngSample
    {
        const int Size = 512;

        /// <summary>Idle, talking, blinking, talking + blinking.</summary>
        public static Texture2D[] Make() => new[] { Face(false, false), Face(true, false), Face(false, true), Face(true, true) };

        static Texture2D Face(bool open, bool closed)
        {
            var skin = new Color(1f, 0.62f, 0.80f);
            var ink = new Color(0.12f, 0.08f, 0.20f);
            var pixels = new Color32[Size * Size];
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    var p = new Vector2((x + 0.5f) / Size - 0.5f, (y + 0.5f) / Size - 0.5f);
                    float head = p.magnitude - 0.44f;
                    var colour = head > -0.018f ? ink : skin;
                    float alpha = Mathf.Clamp01(0.5f - head * Size);

                    var eye = new Vector2(Mathf.Abs(p.x) - 0.16f, p.y - 0.08f);
                    bool onEye = closed
                        ? Mathf.Abs(eye.x) < 0.07f && Mathf.Abs(eye.y) < 0.012f
                        : Ellipse(eye, 0.045f, 0.07f);
                    var mouth = new Vector2(p.x, p.y + 0.17f);
                    bool onMouth = open
                        ? Ellipse(mouth, 0.09f, 0.085f)
                        : Mathf.Abs(mouth.x) < 0.08f && Mathf.Abs(mouth.y) < 0.012f;
                    if (onEye || onMouth) colour = ink;

                    colour.a = alpha;
                    pixels[y * Size + x] = colour;
                }
            }
            var texture = new Texture2D(Size, Size, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp };
            texture.SetPixels32(pixels);
            texture.Apply(true, true);
            return texture;
        }

        static bool Ellipse(Vector2 p, float rx, float ry) => p.x * p.x / (rx * rx) + p.y * p.y / (ry * ry) < 1f;
    }
}
