using VRageMath;

namespace WarpDriveMod
{
    public static class CruiseLock
    {
        public const double ReachedMeters = 500.0;

        private static WarpDrive JumpDrive(WarpSystem ws)
        {
            if (ws == null)
                return null;

            HyperspaceSystem hs = ws.hyperspace;
            if (hs != null && hs.hostDrive != null && hs.hostDrive.supportsHyperspace)
                return hs.hostDrive;

            return ws.capitalFSD != null ? ws.capitalFSD.hostDrive : null;
        }

        public static bool TryGet(WarpSystem ws, out Vector3D coords, out string name)
        {
            coords = Vector3D.Zero;
            name = "";
            if (ws == null)
                return false;

            WarpDrive jumpDrive = JumpDrive(ws);
            if (jumpDrive != null)
            {
                var jump = new HyperspaceControls.HyperspaceAdapter(jumpDrive);
                if (!jump.isValid || jump.mode != HyperspaceSystem.JumpMode.gpsWaypoint || !jump.SelectedGpsCoords.HasValue)
                    return false;

                coords = jump.SelectedGpsCoords.Value;
                name = jump.selectedGpsName;
                return true;
            }

            if (!ws.CruiseTargetCoords.HasValue)
                return false;

            coords = ws.CruiseTargetCoords.Value;
            name = ws.cruiseTargetName;
            return true;
        }

        public static void Set(WarpSystem ws, Vector3D coords, string name)
        {
            if (ws == null)
                return;

            ws.CruiseTargetCoords = coords;
            ws.cruiseTargetName = name ?? string.Empty;
        }

        public static void Clear(WarpSystem ws)
        {
            if (ws == null)
                return;

            ws.CruiseTargetCoords = null;
            ws.cruiseTargetName = string.Empty;

            WarpDrive jumpDrive = JumpDrive(ws);
            if (jumpDrive == null)
                return;

            var jump = new HyperspaceControls.HyperspaceAdapter(jumpDrive);
            if (jump.isValid && jump.isIdle)
            {
                jump.mode = HyperspaceSystem.JumpMode.manualDistance;
                jump.SelectedGpsCoords = null;
                jump.selectedGpsName = string.Empty;
            }
        }
    }
}