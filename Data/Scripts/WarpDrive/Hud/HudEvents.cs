using System;
using System.Collections.Generic;
using ProtoBuf;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;

namespace WarpDriveMod
{
    public enum HudSeverity
    {
        Info = 0,
        Success = 1,
        Warning = 2,
        Critical = 3
    }

    public enum HudRoute
    {
        Local = 0,
        Server = 1
    }

    [ProtoContract]
    public class HudEventMessage
    {
        [ProtoMember(1)]
        public string text { get; set; }

        [ProtoMember(2)]
        public int severity { get; set; }

        [ProtoMember(3)]
        public float seconds { get; set; }
    }

    public static class HudEvents
    {
        public static bool clientPress;

        private static readonly List<IMyPlayer> players = new List<IMyPlayer>();
        private static readonly List<IMyCubeGrid> group = new List<IMyCubeGrid>();

        public static void Unload()
        {
            players.Clear();
            group.Clear();
        }

        private static readonly string[] CriticalKeywords =
        {
            "HYPERDICTION DETECTED", "EMERGENCY", "OVERHEAT", "POWER FAIL", "CONDUIT",
            "CONTROL LOST", "CHARGE COLLAPSED", "OCCUPANT NOT SEATED", "FS DRIVE OFFLINE", "DRIVE DAMAGED", "FS DRIVE FAILURE"
        };

        public static HudSeverity Classify(string text, string font)
        {
            string upper = text.ToUpperInvariant();
            for (int i = 0; i < CriticalKeywords.Length; i++)
            {
                if (upper.Contains(CriticalKeywords[i]))
                    return HudSeverity.Critical;
            }

            if (font == "Red")
                return HudSeverity.Warning;
            if (font == "Green")
                return HudSeverity.Success;
            return HudSeverity.Info;
        }

        public static void PostLocal(string text, int milliseconds, string font)
        {
            Post(0L, 0L, text, Classify(text, font), HudRoute.Local, milliseconds / 1000f);
        }

        public static void PostDrive(long gridId, long playerId, string text, HudSeverity severity, float seconds)
        {
            if (string.IsNullOrEmpty(text))
                return;

            if (MyAPIGateway.Multiplayer.IsServer)
                Post(gridId, playerId, text, severity, HudRoute.Server, seconds);
            else if (clientPress)
                Post(gridId, playerId, text, severity, HudRoute.Local, seconds);
        }

        public static void Post(long gridId, long playerId, string text, HudSeverity severity, HudRoute route, float seconds = 4f)
        {
            if (string.IsNullOrEmpty(text))
                return;

            if (route == HudRoute.Local)
            {
                if (IsLocalTarget(gridId, playerId))
                    Deliver(text, severity, seconds);
                return;
            }

            if (!MyAPIGateway.Multiplayer.IsServer)
                return;

            players.Clear();
            MyAPIGateway.Players.GetPlayers(players);
            CollectGroup(gridId);

            byte[] data = null;
            IMyPlayer local = MyAPIGateway.Session?.Player;
            for (int i = 0; i < players.Count; i++)
            {
                IMyPlayer p = players[i];
                if (!IsRecipient(p, gridId, playerId))
                    continue;

                if (local != null && p.IdentityId == local.IdentityId && !MyAPIGateway.Utilities.IsDedicated)
                {
                    Deliver(text, severity, seconds);
                    continue;
                }

                if (data == null)
                    data = MyAPIGateway.Utilities.SerializeToBinary(new HudEventMessage { text = text, severity = (int)severity, seconds = seconds });
                MyAPIGateway.Multiplayer.SendMessageTo(WarpDriveSession.hudEventPacket, data, p.SteamUserId);
            }
        }

        public static void Receive(byte[] data)
        {
            try
            {
                var msg = MyAPIGateway.Utilities.SerializeFromBinary<HudEventMessage>(data);
                if (msg != null)
                    Deliver(msg.text, (HudSeverity)msg.severity, msg.seconds);
            }
            catch (Exception)
            {
            }
        }

        private static void Deliver(string text, HudSeverity severity, float seconds)
        {
            if (MyAPIGateway.Utilities.IsDedicated)
                return;

            FsdHud.PushEvent(text, severity, seconds);
        }

        private static bool IsLocalTarget(long gridId, long playerId)
        {
            if (MyAPIGateway.Utilities.IsDedicated)
                return false;

            IMyPlayer local = MyAPIGateway.Session?.Player;
            if (local == null)
                return false;

            if (gridId == 0L && playerId == 0L)
                return true;

            CollectGroup(gridId);
            return IsRecipient(local, gridId, playerId);
        }

        private static bool IsRecipient(IMyPlayer player, long gridId, long playerId)
        {
            if (player == null)
                return false;

            if (playerId > 0)
            {
                if (player.IdentityId != playerId)
                    return false;

                IMyCubeGrid aboardShip = gridId != 0L && group.Count > 0 ? AboardGrid(player) : null;
                return aboardShip == null || group.Contains(aboardShip);
            }

            if (gridId != 0L && group.Count > 0)
            {
                IMyCubeGrid aboard = AboardGrid(player);
                return aboard != null && group.Contains(aboard);
            }

            return gridId == 0L;
        }

        private static void CollectGroup(long gridId)
        {
            group.Clear();
            var grid = MyAPIGateway.Entities.GetEntityById(gridId) as IMyCubeGrid;
            if (grid != null)
                MyAPIGateway.GridGroups.GetGroup(grid, GridLinkTypeEnum.Physical, group);
        }

        public static IMyCubeGrid AboardGrid(IMyPlayer player)
        {
            var block = player.Controller?.ControlledEntity?.Entity as IMyCubeBlock ?? player.Character?.Parent as IMyCubeBlock;
            return block?.CubeGrid;
        }
    }
}
