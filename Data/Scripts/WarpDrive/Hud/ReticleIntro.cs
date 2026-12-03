using System;
using VRageMath;

namespace WarpDriveMod
{
    public class ReticleIntro
    {
        public const float RingSeconds = 0.8f;
        private const float DrawStart = 0.35f;
        private const float DrawSeconds = 0.55f;
        private const float EdgeWidth = 0.12f;

        private float time;

        public void Reset()
        {
            time = 0f;
        }

        public void Advance(float dt)
        {
            time += dt;
        }

        private static float EaseOut(float t)
        {
            t = MathHelper.Clamp(t, 0f, 1f);
            float inv = 1f - t;
            return 1f - inv * inv * inv;
        }

        public float Ring
        {
            get { return HudSettings.Current.Effects ? EaseOut(time / RingSeconds) : 1f; }
        }

        public float Draw
        {
            get { return HudSettings.Current.Effects ? EaseOut((time - DrawStart) / DrawSeconds) : 1f; }
        }

        public float RadiusScale
        {
            get
            {
                if (!HudSettings.Current.Effects || time >= RingSeconds)
                    return 1f;
                return 1f + 0.08f * (float)Math.Sin(Math.PI * time / RingSeconds);
            }
        }

        public bool Shown(float fraction)
        {
            return fraction <= Ring;
        }

        public float Edge(float fraction)
        {
            if (!HudSettings.Current.Effects || time >= DrawStart + DrawSeconds)
                return 0f;

            float behind = Ring - fraction;
            return behind < 0f || behind > EdgeWidth ? 0f : 1f - behind / EdgeWidth;
        }
    }
}
