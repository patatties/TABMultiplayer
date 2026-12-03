using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DXVision;
using HarmonyLib;
using TABMultiplayer.Net;
using ZX;
using ZX.Components;
using ZX.Entities;

namespace TABMultiplayer.UI
{
    /// <summary>
    /// See what the other players of your settlement have selected (user, 2026-12-03): a circle in their lobby colour
    /// around each of their selected units and buildings, a little wider than the game's own selection circle so both
    /// show when two players select the same unit. Players of another settlement are never shown (versus).
    /// Display only: the selection travels through the lobby layer (Session.SendSelection), never through lockstep, and
    /// nothing here reads or writes simulation state other than positions for drawing.
    /// </summary>
    internal static class RemoteSelections
    {
        private const int MaxIds = 60;
        private static readonly object Gate = new object();
        private static readonly Dictionary<int, ulong[]> Selections = new Dictionary<int, ulong[]>(); // player -> IDs
        private static readonly Dictionary<(int Player, ulong Id), DXObject> Rings = new Dictionary<(int, ulong), DXObject>();
        private static readonly Stopwatch SendTimer = Stopwatch.StartNew();
        private static readonly Stopwatch Resend = Stopwatch.StartNew();
        private static string _lastSent = "";
        private static bool _hooked;
        public static long Received;
        private static readonly Stopwatch LogTimer = Stopwatch.StartNew();

        public static void Init()
        {
            if (_hooked) return;
            _hooked = true;
            Session.RemoteSelection += (player, ids) =>
            {
                lock (Gate) Selections[player] = ids;
                Received++;
            };
        }

        public static void Reset()
        {
            lock (Gate) Selections.Clear();
            foreach (DXObject ring in Rings.Values) Remove(ring);
            Rings.Clear();
            _lastSent = "";
        }

        private static bool InGame =>
            Lockstep.Active && Session.Current == Session.Phase.InGame && Determinism.DeterminismTest.LevelReady
            && DXIsometricGridObject.Current?.IsometricMiddle != null;

        /// <summary>Main thread, before drawing.</summary>
        [HarmonyPatch(typeof(DXGame), "RenderFrame")]
        private static class RenderFramePatch
        {
            [HarmonyPrefix]
            private static void Prefix()
            {
                try
                {
                    Init();
                    if (!InGame) { if (Rings.Count > 0) Reset(); return; }
                    SendOwn();
                    Draw();
                }
                catch (Exception ex) { Log.Error("RemoteSelections: frame failed", ex); }
            }
        }

        private static void SendOwn()
        {
            if (SendTimer.ElapsedMilliseconds < 250) return;
            SendTimer.Restart();
            ulong[] ids = CSelectable.AllSelected.ToList().Select(s => s.Entity?.ID ?? 0).Where(id => id != 0)
                .OrderBy(id => id).Take(MaxIds).ToArray();
            string key = string.Join(",", ids);
            // On a change, and every 3 s while something is selected (a player who joins again sees it too).
            if (key == _lastSent && (ids.Length == 0 || Resend.ElapsedMilliseconds < 3000)) return;
            _lastSent = key;
            Resend.Restart();
            Session.SendSelection(ids);
        }

        private static bool SameSettlement(int player)
        {
            if (!Settlements.Settlements.Active) return true;
            return Settlements.Settlements.SettlementOfPlayer(player) == Settlements.Settlements.SettlementOfPlayer(Lockstep.LocalPlayer);
        }

        private static void Draw()
        {
            List<KeyValuePair<int, ulong[]>> all;
            lock (Gate) all = Selections.ToList();
            var wanted = new HashSet<(int, ulong)>();
            DXGame game = DXGame.Current;
            // One colony shared by everyone: our own selection circles in our own lobby colour too, so every colour means
            // one player (the game's own green equals player 2's colour). Settlement games colour them already (Colors).
            if (!Settlements.Settlements.Active && Session.Slots.Count(s => s.Taken) > 1)
            {
                System.Drawing.Color own = Settlements.Colors.PlayerColor(Lockstep.LocalPlayer);
                foreach (CSelectable s in CSelectable.AllSelected.ToList())
                    if (s?._OSelector != null && s._OSelector.ColorHue != own) s._OSelector.ColorHue = own;
            }
            foreach (var kv in all)
            {
                int player = kv.Key;
                if (player == Lockstep.LocalPlayer || !SameSettlement(player)) continue;
                foreach (ulong id in kv.Value)
                {
                    if (!(game.GetEntityByID(id) is ZXEntity e) || e.Disposed || e.get_CSelectable() == null) continue;
                    var key = (player, id);
                    wanted.Add(key);
                    if (!Rings.TryGetValue(key, out DXObject ring))
                    {
                        ring = MakeRing(e, player);
                        if (ring == null) continue;
                        Rings[key] = ring;
                    }
                    float size = e.Width * e.SelectorAreaFactor * 1.18f;
                    ring.Width = size;
                    ring.Height = size;
                    ring.Center = e.Position;
                }
            }
            foreach (var key in Rings.Keys.Where(k => !wanted.Contains(k)).ToList())
            {
                Remove(Rings[key]);
                Rings.Remove(key);
            }
            if (LogTimer.ElapsedMilliseconds > 30000)
            {
                LogTimer.Restart();
                Log.Info("RemoteSelections: " + Rings.Count + " circle(s) of other players shown; " + Received + " selection message(s) received");
            }
        }

        private static DXObject MakeRing(ZXEntity e, int player)
        {
            var ring = new DXObject { InheritImageAttributes = false };
            bool building = e is Building;
            if (!building) Images.Interface.get__Selector_Circle().SetImageFor(ring);
            else
            {
                switch (Math.Min(5, Math.Max(1, e.CellSize.Width)))
                {
                    case 1: Images.Interface.get__Selector1x1().SetImageFor(ring); break;
                    case 2: Images.Interface.get__Selector2x2().SetImageFor(ring); break;
                    case 3: Images.Interface.get__Selector3x3().SetImageFor(ring); break;
                    case 4: Images.Interface.get__Selector4x4().SetImageFor(ring); break;
                    default: Images.Interface.get__Selector5x5().SetImageFor(ring); break;
                }
            }
            ring.ColorHue = Settlements.Colors.PlayerColor(player);
            DXIsometricGridObject.Current.IsometricMiddle.AddObject(ring);
            return ring;
        }

        private static void Remove(DXObject ring)
        {
            try { ring.Parent?.RemoveObject(ring); } catch { }
        }
    }
}
