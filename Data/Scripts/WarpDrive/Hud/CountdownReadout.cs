using System;
using System.Globalization;
using RichHudFramework.UI;
using VRageMath;

namespace WarpDriveMod
{
    public class CountdownReadout
    {
        private readonly Label label;
        private readonly Color color;
        private float seconds;
        private bool running;

        public CountdownReadout(HudParentBase parent, Vector2 offset, Color color)
        {
            this.color = color;
            label = HudDraw.NewLabel(parent, new Vector2(240f, 48f), offset);
            label.Visible = false;
        }

        public void Reset()
        {
            running = false;
            label.Visible = false;
        }

        public void Update(bool show, float modelSeconds, float dt)
        {
            label.Visible = show;
            if (!show)
            {
                running = false;
                return;
            }

            if (!running || Math.Abs(seconds - dt - modelSeconds) > 0.1f)
            {
                seconds = modelSeconds;
            }
            else
            {
                float extrapolated = seconds - dt;
                seconds = extrapolated + (modelSeconds - extrapolated) * 0.25f;
            }
            running = true;

            int total = (int)(Math.Max(0f, seconds) * 10000f);
            var inv = CultureInfo.InvariantCulture;
            string text = (total / 10000).ToString(inv) + "." + ((total / 100) % 100).ToString("00", inv) + "." + (total % 100).ToString("00", inv);
            Color digits = Color.Lerp(color, Color.White, MathHelper.Clamp(1f - seconds, 0f, 1f));
            label.TextBoard.SetText(text, HudPalette.Number(digits, 1.55f, TextAlignment.Center));
        }
    }
}
