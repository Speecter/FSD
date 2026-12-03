using System;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using VRage.Utils;

namespace WarpDriveMod
{
    public static class HudSounds
    {
        public static readonly MySoundPair Lock = new MySoundPair("HudLockingSuccess", true);
        public static readonly MySoundPair TargetSet = new MySoundPair("ArcHudItem", true);
        public static readonly MySoundPair TargetReached = new MySoundPair("ArcHudObjectiveComplete", true);

        private static MyEntity3DSoundEmitter emitter;
        private static MyEntity3DSoundEmitter pingEmitter;

        public static void Play(MySoundPair sound, bool ping = false)
        {
            if (!HudSettings.Current.Ping || MyAPIGateway.Utilities.IsDedicated)
                return;

            try
            {
                MyEntity3DSoundEmitter target = ping ? pingEmitter : emitter;
                if (target == null)
                {
                    target = new MyEntity3DSoundEmitter(null) { CanPlayLoopSounds = false };
                    if (ping)
                        pingEmitter = target;
                    else
                        emitter = target;
                }

                var camera = MyAPIGateway.Session?.Camera;
                if (camera != null)
                    target.SetPosition(camera.Position);

                target.PlaySound(sound, true, force2D: true, alwaysHearOnRealistic: true);
            }
            catch (Exception)
            {
            }
        }

        public static void Close()
        {
            try
            {
                if (emitter != null)
                    emitter.StopSound(true);
                if (pingEmitter != null)
                    pingEmitter.StopSound(true);
            }
            catch (Exception)
            {
            }
            emitter = null;
            pingEmitter = null;
        }
    }
}
