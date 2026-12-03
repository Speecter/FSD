using System;
using RichHudFramework.UI;
using Sandbox.ModAPI;
using VRageMath;

namespace WarpDriveMod
{
    public class GpsLockMarker : HudElementBase
    {
        private const float BoxHalf = 20f;
        private const float EdgeMarginX = 70f;
        private const float EdgeMarginY = 90f;

        private readonly Label label;
        private bool onScreen;
        private Vector2 edgeDir;
        private Color color;
        private string shownText;

        public GpsLockMarker(HudParentBase parent) : base(parent)
        {
            Size = new Vector2(BoxHalf * 2f);
            label = HudDraw.NewLabel(this, new Vector2(260f, 18f), new Vector2(0f, -BoxHalf - 14f));
            Visible = false;
        }

        public void Update(FsdHudModel m, Vector2 halfView, double distance)
        {
            var camera = MyAPIGateway.Session?.Camera;
            if (!m.HasGpsLock || camera == null)
            {
                Visible = false;
                return;
            }

            Vector3D toTarget = m.GpsCoords - camera.Position;
            double length = toTarget.Length();
            if (length < 1.0)
            {
                Visible = false;
                return;
            }

            Vector3D v = Vector3D.TransformNormal(toTarget / length, camera.ViewMatrix);
            MatrixD proj = camera.ProjectionMatrix;

            Vector2 pos = Vector2.Zero;
            onScreen = false;
            if (v.Z < -0.01)
            {
                float x = (float)(proj.M11 * v.X / -v.Z);
                float y = (float)(proj.M22 * v.Y / -v.Z);
                pos = new Vector2(x * halfView.X, y * halfView.Y);
                onScreen = Math.Abs(pos.X) < halfView.X - EdgeMarginX && Math.Abs(pos.Y) < halfView.Y - EdgeMarginY;
            }

            if (!onScreen)
            {
                edgeDir = new Vector2((float)v.X, (float)v.Y);
                if (edgeDir.LengthSquared() < 1e-8f)
                    edgeDir = new Vector2(0f, -1f);
                edgeDir.Normalize();

                float sx = (halfView.X - EdgeMarginX) / Math.Max(Math.Abs(edgeDir.X), 1e-4f);
                float sy = (halfView.Y - EdgeMarginY) / Math.Max(Math.Abs(edgeDir.Y), 1e-4f);
                pos = edgeDir * Math.Min(sx, sy);
            }

            color = HudPalette.Fade(m.Phase == HudPhase.Countdown ? HudPalette.Ready : HudPalette.Primary, 0.9f);
            Offset = pos;
            Visible = true;

            label.Offset = new Vector2(0f, !onScreen && pos.Y < 0f ? BoxHalf + 14f : -BoxHalf - 14f);

            string text = m.GpsName + "  " + HudFormat.Distance(distance);
            if (text != shownText)
            {
                shownText = text;
                label.TextBoard.SetText(text, HudPalette.Number(HudPalette.Primary, 0.72f, TextAlignment.Center));
            }
        }

        protected override void Draw()
        {
            MatrixD[] space = HudSpace.PlaneToWorldRef;
            Vector2 c = Position;

            if (onScreen)
            {
                HudDraw.Brackets(space, c, BoxHalf, 8f, 2f, color);
                HudDraw.Diamond(space, c, 2.5f, color);
            }
            else
            {
                HudDraw.Chevron(space, c + edgeDir * 10f, edgeDir, 12f, 3f, color);
                HudDraw.Chevron(space, c, edgeDir, 12f, 3f, color);
            }
        }
    }
}
