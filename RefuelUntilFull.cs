using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Aurora;
using AuroraPatch;
using HarmonyLib;

namespace RefuelUntilFull
{
    /// <summary>
    /// Adds two fleet orders that behave like Aurora's own refuel orders, except they only complete once every
    /// ship in the fleet is full -- the same idea as "Load All Minerals Until Full":
    ///
    ///   "Refuel from Colony Until Full"                (clone of action 7   "Refuel from Colony")
    ///   "Refuel from Stationary Tankers Until Full"    (clone of action 210 "Refuel from Stationary Tankers")
    ///
    /// Vanilla ends both orders the moment the source (colony stockpile / tanker or harvester station) has nothing
    /// left to give, so fleets leave half-empty. These orders keep the fleet in place and keep topping up as fuel
    /// becomes available again, then finish when everyone is full.
    ///
    /// Targets Aurora C# 3.3.1. How it works (all found by reading Aurora.exe, see RefuelUntilFullLogic for details):
    ///   1. a3.k3()               -> postfix registers copies of the vanilla actions under new ids.
    ///   2. a3.a7(decimal)        -> transpiler: inside the fleet-order pass, the new ids read as the vanilla ids,
    ///                               so movement, arrival and the dispatch to Aurora's refuel code all just work.
    ///   3. gj.w(decimal, ic)     -> same transpiler: this routine re-checks the action id to decide who donates
    ///                               and who receives (tanker order only).
    ///   4. gj.b9(decimal, ic)    -> postfix (colony order):  not full + colony empty -> keep waiting.
    ///      gj.w(decimal, ic)     -> postfix (tanker order):  not full + tanker empty  -> keep waiting.
    /// </summary>
    public class RefuelUntilFull : AuroraPatch.Patch
    {
        public override string Description =>
            "Adds \"Refuel from Colony Until Full\" and \"Refuel from Stationary Tankers Until Full\" fleet orders. " +
            "Like the standard refuel orders, but the fleet waits for more fuel (colony stockpile, or a tanker / fuel " +
            "harvester station that is still producing) instead of leaving half-empty, and only completes once every " +
            "ship is full (similar to \"Load All Minerals Until Full\").";

        public override IEnumerable<string> Dependencies => new List<string>();

        protected override void Loaded(Harmony harmony)
        {
            RefuelUntilFullLogic.Owner = this;

            if (RefuelUntilFullLogic.ColonyActionId == RefuelUntilFullLogic.TankerActionId)
            {
                LogError("[RefuelUntilFull] NOT enabled: the two derived action ids are identical.");
                return;
            }

            // Everything is looked up first; if anything is missing nothing is patched, so the game can
            // never be left with a half-installed order.
            MethodInfo registerTarget = AccessTools.Method(typeof(global::a3), "k3", new Type[0]);
            MethodInfo orderPassTarget = AccessTools.Method(typeof(global::a3), "a7", new[] { typeof(decimal) });
            MethodInfo colonyTarget = AccessTools.Method(typeof(global::gj), "b9", new[] { typeof(decimal), typeof(global::ic) });
            MethodInfo tankerTarget = AccessTools.Method(typeof(global::gj), "w", new[] { typeof(decimal), typeof(global::ic) });

            if (registerTarget == null || orderPassTarget == null)
            {
                LogError(string.Format(
                    "[RefuelUntilFull] NOT enabled (a3.k3={0}, a3.a7(decimal)={1}). " +
                    "Aurora.exe probably changed (obfuscated names move between versions).",
                    registerTarget != null, orderPassTarget != null));
                return;
            }

            // --- Step 1: inside a3.a7 our ids must read as the vanilla ids. Required by both orders.
            MethodInfo orderPassTranspiler = AccessTools.Method(typeof(RefuelUntilFullLogic), nameof(RefuelUntilFullLogic.OrderPassTranspiler));
            harmony.Patch(orderPassTarget, null, null, new HarmonyMethod(orderPassTranspiler), null);

            if (RefuelUntilFullLogic.OrderPassReplacedCount != RefuelUntilFullLogic.ExpectedOrderPassIdReads)
            {
                int found = RefuelUntilFullLogic.OrderPassReplacedCount;
                TryUnpatch(harmony, orderPassTarget, orderPassTranspiler);
                LogError(string.Format(
                    "[RefuelUntilFull] NOT enabled: expected {0} action-id reads in a3.a7(decimal) but found {1}. " +
                    "The game's order loop is not the version this mod was written for.",
                    RefuelUntilFullLogic.ExpectedOrderPassIdReads, found));
                return;
            }

            // --- Step 2: "Refuel from Colony Until Full". Independent of the tanker order.
            bool colonyOk = colonyTarget != null && colonyTarget.ReturnType == typeof(decimal);
            if (colonyOk)
            {
                harmony.Patch(colonyTarget, null, new HarmonyMethod(
                    AccessTools.Method(typeof(RefuelUntilFullLogic), nameof(RefuelUntilFullLogic.RefuelFromColonyPostfix))), null, null);
                RefuelUntilFullLogic.ColonyOrderEnabled = true;
            }
            else
            {
                LogError("[RefuelUntilFull] \"" + RefuelUntilFullLogic.ColonyActionName + "\" NOT enabled: gj.b9(decimal, ic) not found.");
            }

            // --- Step 3: "Refuel from Stationary Tankers Until Full". Needs gj.w(decimal, ic) remapped too.
            bool tankerOk = tankerTarget != null && tankerTarget.ReturnType == typeof(decimal) && RefuelUntilFullLogic.InitializeTankerSupport();
            if (tankerOk)
            {
                MethodInfo tankerTranspiler = AccessTools.Method(typeof(RefuelUntilFullLogic), nameof(RefuelUntilFullLogic.TankerTranspiler));
                harmony.Patch(tankerTarget, null, new HarmonyMethod(
                    AccessTools.Method(typeof(RefuelUntilFullLogic), nameof(RefuelUntilFullLogic.StationaryTankerPostfix))),
                    new HarmonyMethod(tankerTranspiler), null);

                if (RefuelUntilFullLogic.TankerReplacedCount == RefuelUntilFullLogic.ExpectedTankerIdReads)
                {
                    RefuelUntilFullLogic.TankerOrderEnabled = true;
                }
                else
                {
                    int found = RefuelUntilFullLogic.TankerReplacedCount;
                    TryUnpatch(harmony, tankerTarget, tankerTranspiler);
                    LogError(string.Format(
                        "[RefuelUntilFull] \"{0}\" NOT enabled: expected {1} action-id reads in gj.w(decimal, ic) but found {2}.",
                        RefuelUntilFullLogic.TankerActionName, RefuelUntilFullLogic.ExpectedTankerIdReads, found));
                }
            }
            else
            {
                LogError("[RefuelUntilFull] \"" + RefuelUntilFullLogic.TankerActionName +
                         "\" NOT enabled: gj.w(decimal, ic) or one of the fields it needs was not found.");
            }

            if (!RefuelUntilFullLogic.ColonyOrderEnabled && !RefuelUntilFullLogic.TankerOrderEnabled)
            {
                TryUnpatch(harmony, orderPassTarget, orderPassTranspiler);
                LogError("[RefuelUntilFull] Neither order could be enabled; mod inactive.");
                return;
            }

            // --- Step 4: register the actions themselves (every time Aurora loads DIM_MoveAction,
            //     which happens before saved orders are loaded).
            harmony.Patch(registerTarget, null, new HarmonyMethod(
                AccessTools.Method(typeof(RefuelUntilFullLogic), nameof(RefuelUntilFullLogic.RegisterActionsPostfix))), null, null);

            LogInfo(string.Format("[RefuelUntilFull] Active. \"{0}\" (id {1}): {2} | \"{3}\" (id {4}): {5}",
                RefuelUntilFullLogic.ColonyActionName, RefuelUntilFullLogic.ColonyActionId,
                RefuelUntilFullLogic.ColonyOrderEnabled ? "Enabled" : "DISABLED",
                RefuelUntilFullLogic.TankerActionName, RefuelUntilFullLogic.TankerActionId,
                RefuelUntilFullLogic.TankerOrderEnabled ? "Enabled" : "DISABLED"));
        }

        private void TryUnpatch(Harmony harmony, MethodInfo original, MethodInfo patch)
        {
            try { harmony.Unpatch(original, patch); }
            catch (Exception e) { LogError("[RefuelUntilFull] Could not remove patch from " + original.Name + ": " + e.Message); }
        }
    }

    public static class RefuelUntilFullLogic
    {
        // ------------------------------------------------------------------ Order identities
        //
        // These ids are stored in saved games (FCT_MoveOrders.MoveActionID), so they must be the same in every
        // session. Aurora has no id allocator for move actions, so each id is derived from a hash of a unique,
        // permanent key (FNV-1a, mapped into 1,000,000..2,000,000,000). Vanilla uses 1..237, so no clash there, and
        // another mod would have to hash to the same value by chance. Registration still checks for that and
        // refuses (with a log line) instead of silently using another number. NEVER change the keys once orders exist.

        public const string ColonyIdKey = "RefuelUntilFull/RefuelFromColonyUntilFull";
        public const string TankerIdKey = "RefuelUntilFull/RefuelFromStationaryTankersUntilFull";
        private const int IdRangeMin = 1000000;
        private const int IdRangeMax = 2000000000;

        /// <summary>= 331224606</summary>
        public static readonly int ColonyActionId = StableId(ColonyIdKey, IdRangeMin, IdRangeMax);
        /// <summary>= 231218432</summary>
        public static readonly int TankerActionId = StableId(TankerIdKey, IdRangeMin, IdRangeMax);

        public static int StableId(string key, int min, int max)
        {
            unchecked
            {
                uint hash = 2166136261;                 // FNV-1a
                foreach (char c in key) { hash ^= c; hash *= 16777619; }
                return min + (int)(hash % (uint)(max - min));
            }
        }

        /// <summary>DIM_MoveAction 7 = "Refuel from Colony".</summary>
        public const int VanillaRefuelFromColonyId = 7;

        /// <summary>DIM_MoveAction 210 = "Refuel from Stationary Tankers".</summary>
        public const int VanillaRefuelFromTankersId = 210;

        public const string ColonyActionName = "Refuel from Colony Until Full";
        public const string TankerActionName = "Refuel from Stationary Tankers Until Full";

        // Vanilla (3.3.1): Refuel from Colony = 550, Refuel Stationary Fleet = 552, ... to Minimum = 553,
        // Refuel from Stationary Tankers = 554, Refuel to Minimum from Stationary Tankers = 555. 551 and 556 are free.
        public const int ColonyDisplayOrder = 551;
        public const int TankerDisplayOrder = 556;

        // ------------------------------------------------------------------ Verified against Aurora C# 3.3.1 Aurora.exe
        //
        // (Names in 2.7.1 -> 3.3.1:  a0->a3 (game state), f4->gj (fleet), hu->ic (order), ho->h6 (move action),
        //  fj->fv (action id enum), h1->i7 (colony), a2->a5 (ship), ah->ak (ship class), kp.bk->l4.bw.)
        //
        // h6.b = MoveActionID (type fv), h6.w = "SpecifyQuanitity" column, h6.z = Description, h6.d = DisplayOrder,
        // h6.y = StationaryAction.
        // ic.h = the order's action (h6), ic.g = destination colony (i7), ic.l = destination fleet id,
        // ic.t = specified quantity, ic.z = order completed.
        //
        // a3.k3()               Loads DIM_MoveAction into a3.b7 (Dictionary<fv, h6>). Called from the static-data loader
        //                       a3.pi(), which runs before a3.kw() loads FCT_MoveOrders.
        // a3.a7(decimal)        The fleet-order pass. Reads h6.b 12 times: two are the action dispatchers (execute / arrive).
        //                       Refuel from Colony  (7)   -> time = gj.b9(time, order);  finished if time > 0.
        //                       Refuel from Tankers (210) -> time = gj.w(time, order);   finished if time > 0.
        //                       Both routines return the UNUSED part of the time slice, so "everyone full" and
        //                       "source is empty" look identical to a7 -- which is exactly the problem.
        // gj.b9(decimal, ic)    Vanilla colony refuel. i7.bc = colony fuel stockpile, a5.cc = ship fuel.
        //                       Returns early (all time unused) if the colony is gone, has no refuelling points
        //                       (i7.k(RefuellingPoint) == 0) or has an empty stockpile.
        // gj.w(decimal, ic)     Vanilla tanker refuel. Reads h6.b 6 times itself (210 / 234 / 230 / 233) to decide who
        //                       gives and who receives. 210/234: receivers = this.dx(), donors = target.cz();
        //                       230/233: the other way round. Returns early (all time unused) if:
        //                         - the target fleet (a3.bo[order.l]) does not exist,
        //                         - the target fleet moved this increment (gj.am LastMoveTime == a3.g1 GameTime),
        //                         - target.cz() is null or empty.
        // gj.dx()               Ships of the fleet (receivers).
        // gj.cz()               Donor list. NEW in 3.x: null unless the fleet's first uncompleted order is absent or has
        //                       StationaryAction set (actions 230 / 231 / 233). Otherwise the ships of that fleet with a
        //                       refuelling system (component 61) whose class has ak.an == 1. Independent of fuel held.
        // Tanker rule in gj.w   A donor class with refuel rate ak.a8 below l4.bw only serves small ships (ak.b9 <= 20).
        //                       Donor fuel available = a5.cc - ak.bb (minimum to retain).
        // a5.bf(AuroraComponentType.FuelStorage, false) = ship fuel capacity (what b9 / w themselves use).
        public const int ExpectedOrderPassIdReads = 12;
        public const int ExpectedTankerIdReads = 6;

        /// <summary>Tankers whose class refuel rate is below l4.bw only serve ships with ak.b9 up to this size. Same constant as vanilla.</summary>
        private const decimal SmallShipLimit = 20m;

        internal static AuroraPatch.Patch Owner;
        internal static bool ColonyOrderEnabled;
        internal static bool TankerOrderEnabled;
        internal static int OrderPassReplacedCount;
        internal static int TankerReplacedCount;

        private static FieldInfo _fleetGameField; // gj.w (private) -> owning a3 game state
        private static bool _loggedError;

        /// <summary>Binds the private gj.w (a3) field the tanker order needs. False if it isn't what we expect.</summary>
        internal static bool InitializeTankerSupport()
        {
            _fleetGameField = AccessTools.Field(typeof(global::gj), "w");
            return _fleetGameField != null && _fleetGameField.FieldType == typeof(global::a3);
        }

        // ------------------------------------------------------------------ Action id remapping (transpilers)

        /// <summary>a3.a7(decimal): every "ldfld h6::b" becomes MapActionId.</summary>
        public static IEnumerable<CodeInstruction> OrderPassTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            int replaced;
            List<CodeInstruction> list = ReplaceActionIdReads(instructions, out replaced);
            // Harmony re-runs transpilers whenever another mod patches the same method, so this is "last run", not a running total.
            OrderPassReplacedCount = replaced;
            return list;
        }

        /// <summary>gj.w(decimal, ic): same remapping, so Aurora's tanker routine sees action 210 for our order.</summary>
        public static IEnumerable<CodeInstruction> TankerTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            int replaced;
            List<CodeInstruction> list = ReplaceActionIdReads(instructions, out replaced);
            TankerReplacedCount = replaced;
            return list;
        }

        private static List<CodeInstruction> ReplaceActionIdReads(IEnumerable<CodeInstruction> instructions, out int replaced)
        {
            List<CodeInstruction> list = new List<CodeInstruction>(instructions);
            MethodInfo mapper = AccessTools.Method(typeof(RefuelUntilFullLogic), nameof(MapActionId));

            replaced = 0;
            for (int i = 0; i < list.Count; i++)
            {
                CodeInstruction ins = list[i];
                if (ins.opcode != OpCodes.Ldfld) continue;

                FieldInfo field = ins.operand as FieldInfo;
                if (field == null || field.DeclaringType != typeof(global::h6) || field.Name != ActionIdFieldName) continue;

                // Edit in place so any labels / exception-block markers on this instruction are preserved.
                ins.opcode = OpCodes.Call;
                ins.operand = mapper;
                replaced++;
            }
            return list;
        }

        /// <summary>The h6 field holding the action id (MoveActionID).</summary>
        public const string ActionIdFieldName = "b";

        /// <summary>
        /// Stand-in for "h6.b" inside the patched methods. Same stack effect (h6 -> int32). Our ids read as the vanilla
        /// action they were cloned from; everything else (saving, UI, other mods) still sees the real id.
        /// </summary>
        public static int MapActionId(global::h6 action)
        {
            int id = (int)action.b; // null action -> NullReferenceException, exactly like the original ldfld
            // Only while the order is enabled: if registration found another mod already owns this id, we must not
            // make that mod's action behave like a vanilla refuel order.
            if (ColonyOrderEnabled && id == ColonyActionId) return VanillaRefuelFromColonyId;
            if (TankerOrderEnabled && id == TankerActionId) return VanillaRefuelFromTankersId;
            return id;
        }

        // ------------------------------------------------------------------ "Until full": colony (gj.b9 postfix)

        /// <summary>
        /// Postfix on gj.b9(decimal time, ic order). Vanilla returns the unused part of the time slice and a3.a7
        /// ends the order whenever that is greater than 0. That is right when everyone is full, but it also happens
        /// when the colony has no fuel left, which strands ships half-empty.
        ///
        /// For our order only: if time was left over but a ship still has room and the colony is able to refuel
        /// (it just has nothing in stock), report the whole slice as used. The order then stays queued and tries
        /// again next increment -- exactly how "Load All Minerals Until Full" waits.
        /// </summary>
        public static void RefuelFromColonyPostfix(global::gj __instance, global::ic __1, ref decimal __result)
        {
            try
            {
                if (!ColonyOrderEnabled || __instance == null || __1 == null || __1.h == null) return;
                if ((int)__1.h.b != ColonyActionId) return;

                // Vanilla used up the whole slice: still refuelling this increment, nothing to change.
                if (__result <= 0m) return;

                // Destination colony is gone: let Aurora cancel the order as it normally would.
                global::i7 colony = __1.g;
                if (colony == null) return;

                // Colony has no refuelling capability at all: waiting would be forever. Let Aurora end the order.
                if (colony.k(AuroraProductionCategory.RefuellingPoint) <= 0m) return;

                // Everyone is full: this is the normal completion. Leave vanilla's result alone.
                if (!AnyShipNeedsFuel(__instance, __1)) return;

                // Ships still need fuel and the colony is simply empty at the moment -> keep waiting.
                __result = 0m;
            }
            catch (Exception e)
            {
                LogOnce("[RefuelUntilFull] RefuelFromColonyPostfix error: " + e);
            }
        }

        // ------------------------------------------------------------------ "Until full": stationary tankers (gj.w postfix)

        /// <summary>
        /// Postfix on gj.w(decimal time, ic order), Aurora's refuel-from-stationary-fleet routine. Same contract as
        /// gj.b9: it returns unused time, and a3.a7 ends the order if there is any. That also happens when the
        /// tanker or fuel harvester station has no fuel at the moment, which is exactly when we want to wait.
        ///
        /// For our order only: if time was left over, and at least one ship of this fleet is below its fuel target
        /// AND at least one tanker in the target fleet is allowed to refuel it (by Aurora's own rules, it merely has
        /// nothing in stock right now), report the whole slice as used so the order carries on next increment.
        ///
        /// Cases where vanilla ends the order for reasons that are NOT "tanker is empty" are left alone:
        /// the target fleet is gone, the target fleet moved this increment, or the target is not currently in a state
        /// where it may give fuel (gj.cz() returns null).
        /// </summary>
        public static void StationaryTankerPostfix(global::gj __instance, global::ic __1, ref decimal __result)
        {
            try
            {
                if (!TankerOrderEnabled || __instance == null || __1 == null || __1.h == null) return;
                if ((int)__1.h.b != TankerActionId) return;

                // Vanilla used up the whole slice: still transferring this increment, nothing to change.
                if (__result <= 0m) return;

                global::a3 game = _fleetGameField.GetValue(__instance) as global::a3;
                if (game == null || game.bo == null) return;

                global::gj target;
                if (!game.bo.TryGetValue(__1.l, out target) || target == null) return;

                // Vanilla ends the order if the target fleet moved this increment (LastMoveTime == GameTime).
                if (target.am == game.g1) return;

                if (!AnyShipNeedsFuelFromTankers(__instance, target, __1)) return;

                __result = 0m;
            }
            catch (Exception e)
            {
                LogOnce("[RefuelUntilFull] StationaryTankerPostfix error: " + e);
            }
        }

        /// <summary>
        /// True if some ship in <paramref name="fleet"/> is below its fuel target and some tanker in
        /// <paramref name="target"/> is able to serve it. "Able to serve" mirrors Aurora's own filters:
        ///   donors come from target.cz(): ships of the target fleet with a refuelling system and a tanker class
        ///   (null if the target's current order is not a stationary action, in which case vanilla ends the order);
        ///   a donor needs a positive refuel rate (ak.a8);
        ///   a donor with a rate below l4.bw may only serve small ships (ak.b9 &lt;= 20).
        /// It deliberately ignores how much fuel the tanker holds right now -- that is what we are waiting for.
        /// If nobody could ever serve the thirsty ships, we return false and the order ends like the vanilla one,
        /// instead of waiting forever for fuel Aurora would never hand over.
        /// </summary>
        private static bool AnyShipNeedsFuelFromTankers(global::gj fleet, global::gj target, global::ic order)
        {
            List<global::a5> receivers = fleet.dx();
            List<global::a5> donors = target.cz();
            if (receivers == null || donors == null || donors.Count == 0) return false;

            foreach (global::a5 ship in receivers)
            {
                if (ship == null || ship.aw == null) continue;
                if (!ShipNeedsFuel(ship, order)) continue;

                foreach (global::a5 tanker in donors)
                {
                    if (tanker == null || tanker.aw == null) continue;
                    if (tanker.aw.a8 <= 0) continue;
                    if (tanker.aw.a8 >= global::l4.bw || ship.aw.b9 <= SmallShipLimit) return true;
                }
            }
            return false;
        }

        // ------------------------------------------------------------------ Shared fuel check

        /// <summary>True if any ship in the fleet is below its fuel target.</summary>
        private static bool AnyShipNeedsFuel(global::gj fleet, global::ic order)
        {
            List<global::a5> ships = fleet.dx();
            if (ships == null) return false;

            foreach (global::a5 ship in ships)
            {
                if (ship != null && ShipNeedsFuel(ship, order)) return true;
            }
            return false;
        }

        /// <summary>
        /// Uses the same capacity call and the same optional per-order quantity as vanilla gj.b9 / gj.w, so
        /// "full" means exactly what vanilla means by it.
        /// </summary>
        private static bool ShipNeedsFuel(global::a5 ship, global::ic order)
        {
            decimal capacity = ship.bf(AuroraComponentType.FuelStorage, false);
            decimal target = capacity;
            if (order.t > 0m && order.t < capacity) target = order.t;
            return target - ship.cc > 0m;
        }

        // ------------------------------------------------------------------ Register the actions (a3.k3 postfix)

        /// <summary>
        /// Postfix on a3.k3() (loads DIM_MoveAction into a3.b7). Adds a copy of each vanilla refuel action under our ids.
        /// Because each is a copy -- same requirement id, destination flags and so on -- Aurora's own order-list
        /// builder offers it for exactly the same destinations and fleets as the vanilla order, with no extra UI code.
        /// k3() is called by a3.pi() before a3.kw() loads FCT_MoveOrders, so saved orders using these actions always find them.
        /// </summary>
        public static void RegisterActionsPostfix(global::a3 __instance)
        {
            try
            {
                if (__instance == null || __instance.b7 == null) return;

                if (ColonyOrderEnabled &&
                    !RegisterClone(__instance, ColonyActionId, VanillaRefuelFromColonyId, ColonyActionName, ColonyDisplayOrder))
                    ColonyOrderEnabled = false;
                if (TankerOrderEnabled &&
                    !RegisterClone(__instance, TankerActionId, VanillaRefuelFromTankersId, TankerActionName, TankerDisplayOrder))
                    TankerOrderEnabled = false;
            }
            catch (Exception e)
            {
                LogOnce("[RefuelUntilFull] RegisterActionsPostfix error: " + e);
            }
        }

        /// <summary>
        /// Returns true if the action is registered (now or on an earlier call). Returns false, and the caller must
        /// disable the order, if the id is already used by something that is not our own action.
        /// </summary>
        private static bool RegisterClone(global::a3 game, int newId, int vanillaId, string name, int displayOrder)
        {
            global::fv key = (global::fv)newId;

            global::h6 existing;
            if (game.b7.TryGetValue(key, out existing))
            {
                // k3() can run more than once per session; our own earlier entry is fine.
                if (existing != null && existing.z == name) return true;

                Owner.LogError("[RefuelUntilFull] Action id " + newId + " is already used by \"" +
                               (existing != null ? existing.z : "?") + "\" (another mod or a database row). \"" +
                               name + "\" is DISABLED to avoid corrupting orders.");
                return false;
            }

            global::h6 vanilla;
            if (!game.b7.TryGetValue((global::fv)vanillaId, out vanilla) || vanilla == null)
            {
                LogOnce("[RefuelUntilFull] DIM_MoveAction " + vanillaId + " not found; \"" + name + "\" not registered.");
                return true; // not a collision; leave the order enabled state alone
            }

            // Copy every flag from the vanilla action, then override only what differs.
            global::h6 action = new global::h6();
            foreach (FieldInfo field in typeof(global::h6).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                field.SetValue(action, field.GetValue(vanilla));
            }

            action.b = key;                 // MoveActionID
            action.d = displayOrder;        // DisplayOrder
            action.w = false;               // SpecifyQuantity off: fill to capacity, no fuel target to type in
            action.z = name;                // Description

            game.b7.Add(key, action);
            return true;
        }

        // ------------------------------------------------------------------ Helpers

        private static void LogOnce(string message)
        {
            if (_loggedError || Owner == null) return;
            _loggedError = true;
            Owner.LogError(message);
        }
    }
}
