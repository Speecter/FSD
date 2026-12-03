using System;

namespace WarpDriveMod
{
    public static class HudGlitch
    {
        private const string Junk = "#%&@$*!?/\\|<>=+01";

        private static float frameClock;

        public static float Level { get; private set; }

        public static float Burst { get; private set; }

        public static int Frame { get; private set; }

        public static bool Active { get { return Level > 0.01f || Burst > 0f; } }

        public static float Split { get { return Active ? 1.2f + 2.5f * Level + 6f * Burst : 0f; } }

        public static void Update(float level, float burst, float dt)
        {
            Level = level;
            Burst = burst;
            if (!Active)
                return;

            frameClock += dt;
            if (frameClock >= 0.05f)
            {
                frameClock = 0f;
                Frame++;
            }
        }

        public static void Reset()
        {
            Level = 0f;
            Burst = 0f;
            frameClock = 0f;
        }

        public static uint Hash(int a, int b, int c)
        {
            uint h = unchecked((uint)a * 2654435761u ^ (uint)b * 40503u ^ (uint)c * 2246822519u);
            h ^= h >> 15;
            h = unchecked(h * 0x2c1b3c6du);
            h ^= h >> 12;
            h = unchecked(h * 0x297a2d39u);
            h ^= h >> 15;
            return h;
        }

        public static float Unit(int channel, int index)
        {
            return (Hash(Frame, channel, index) & 0xFFFF) / 65535f;
        }

        public static string Corrupt(string text, int channel)
        {
            if (!Active || string.IsNullOrEmpty(text))
                return text;

            float chance = 0.04f * Level + 0.35f * Burst;
            char[] chars = null;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == ' ' || Unit(channel, i) >= chance)
                    continue;

                if (chars == null)
                    chars = text.ToCharArray();
                chars[i] = Junk[(int)(Hash(Frame, channel + 977, i) % (uint)Junk.Length)];
            }
            return chars == null ? text : new string(chars);
        }
    }
}
