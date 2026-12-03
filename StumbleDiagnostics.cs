using System.Collections;
using System.IO;
using System.Reflection;
using System.Text;
using HutongGames.PlayMaker;
using UnityEngine;

namespace Stumble
{
    // DetailedLogging output for how Hornet's sprint, walls and ledge grabs
    // behave. The sprint and the ledge grab are PlayMaker state machines whose
    // steps live in the game's data, not its code, so the mod writes them out
    // while the game runs.
    public partial class StumblePlugin
    {
        // Most sprint state changes to log per session, so the log stays readable.
        private const int MaxSprintStateLogs = 60;

        private bool _sprintFsmDumped;
        private string _lastSprintState;
        private int _sprintStateLogs;

        /// <summary>
        /// With DetailedLogging on: once per session, the first time Hornet sprints: writes the sprint
        /// state machine to BepInEx/Stumble.SprintFsm.txt. Every sprint state
        /// change after that is logged with her control flags.
        /// </summary>
        private void WatchSprint(HeroController hc)
        {
            PlayMakerFSM fsm = hc.sprintFSM;
            if (fsm == null) return;

            string state = fsm.ActiveStateName;
            if (state == _lastSprintState) return;
            string previous = _lastSprintState;
            _lastSprintState = state;

            if (hc.cState.isSprinting && !_sprintFsmDumped)
            {
                _sprintFsmDumped = true;
                DumpFsm(fsm, "Stumble.SprintFsm.txt");
            }

            if (!_sprintFsmDumped || _sprintStateLogs >= MaxSprintStateLogs) return;
            _sprintStateLogs++;

            HeroControllerStates s = hc.cState;
            Vector2 v = hc.Body != null ? hc.Body.linearVelocity : Vector2.zero;
            Log.LogInfo($"Sprint FSM: {previous} -> {state} | isSprinting={s.isSprinting} dashing={s.dashing} " +
                $"onGround={s.onGround} hero_state={hc.hero_state} controlReqlinquished={hc.controlReqlinquished} " +
                $"acceptingInput={hc.acceptingInput} vx={v.x:0.0} RUN_SPEED={hc.RUN_SPEED:0.0} DASH_SPEED={hc.DASH_SPEED:0.0}");
        }

        // ---- Walls and ledges ------------------------------------------------

        // Most wall and ledge log lines per session.
        private const int MaxWallLogs = 200;

        private bool _mantleFsmDumped;
        private string _lastMantleState;
        private string _lastWallFlags;
        private int _wallLogs;

        /// <summary>
        /// With DetailedLogging on: how Hornet's walls and ledge grabs behave. The first
        /// time the mantle state machine leaves its resting state, it's written
        /// to BepInEx/Stumble.MantleFsm.txt. After that, every mantle state
        /// change and every change in her wall flags is logged with her
        /// control flags, speed and height.
        /// </summary>
        private void WatchWalls(HeroController hc)
        {
            if (_wallLogs >= MaxWallLogs) return;
            HeroControllerStates s = hc.cState;

            PlayMakerFSM mantle = hc.mantleFSM;
            string mantleState = mantle != null ? mantle.ActiveStateName : "(none)";
            if (_lastMantleState == null) _lastMantleState = mantleState;

            string flags = $"touchingWall={s.touchingWall} wallSliding={s.wallSliding} wallClinging={s.wallClinging} " +
                $"wallJumping={s.wallJumping} wallScrambling={s.wallScrambling} mantling={s.mantling} " +
                $"mantleRecovery={s.mantleRecovery} onGround={s.onGround}";

            bool mantleChanged = mantleState != _lastMantleState;
            bool flagsChanged = flags != _lastWallFlags;
            if (!mantleChanged && !flagsChanged) return;

            if (mantleChanged && !_mantleFsmDumped && mantle != null)
            {
                _mantleFsmDumped = true;
                DumpFsm(mantle, "Stumble.MantleFsm.txt");
            }

            Vector2 v = hc.Body != null ? hc.Body.linearVelocity : Vector2.zero;
            string what = mantleChanged ? $"Mantle FSM: {_lastMantleState} -> {mantleState}" : $"Wall flags (mantle FSM in {mantleState})";
            Log.LogInfo($"{what} | {flags} hero_state={hc.hero_state} controlReqlinquished={hc.controlReqlinquished} " +
                $"acceptingInput={hc.acceptingInput} vx={v.x:0.0} vy={v.y:0.0} y={hc.transform.position.y:0.00} " +
                $"hasWalljump={PlayerData.instance != null && PlayerData.instance.hasWalljump}");

            _lastMantleState = mantleState;
            _lastWallFlags = flags;
            _wallLogs++;
        }

        private static void DumpFsm(PlayMakerFSM fsm, string fileName)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"FSM \"{fsm.FsmName}\" on {fsm.gameObject.name}");
            sb.AppendLine("Global transitions:");
            if (fsm.Fsm != null && fsm.Fsm.GlobalTransitions != null)
                foreach (FsmTransition tr in fsm.Fsm.GlobalTransitions)
                    sb.AppendLine($"  {tr.EventName} -> {tr.ToState}");

            foreach (FsmState st in fsm.FsmStates)
            {
                sb.AppendLine();
                sb.AppendLine($"[{st.Name}]");
                if (st.Actions != null)
                    foreach (FsmStateAction a in st.Actions)
                        sb.AppendLine("  " + DescribeAction(a));
                if (st.Transitions != null)
                    foreach (FsmTransition tr in st.Transitions)
                        sb.AppendLine($"  on {tr.EventName} -> {tr.ToState}");
            }

            string path = Path.Combine(BepInEx.Paths.BepInExRootPath, fileName);
            try
            {
                File.WriteAllText(path, sb.ToString());
                Log.LogInfo($"Wrote the {fsm.FsmName} state machine to {path}.");
            }
            catch (System.Exception e)
            {
                Log.LogWarning($"Couldn't write {path}: {e.Message}");
            }
        }

        /// <summary>An action's type and its settings, on one line.</summary>
        private static string DescribeAction(FsmStateAction a)
        {
            if (a == null) return "(null)";
            var sb = new StringBuilder(a.GetType().Name);
            if (!a.Enabled) sb.Append(" (disabled)");

            var parts = new System.Collections.Generic.List<string>();
            foreach (FieldInfo f in a.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                object value;
                try { value = f.GetValue(a); } catch { continue; }
                string text = DescribeValue(value);
                if (text == null) continue;
                parts.Add($"{f.Name}={text}");
            }
            if (parts.Count > 0) sb.Append(" { ").Append(string.Join(", ", parts)).Append(" }");
            return sb.ToString();
        }

        private static string DescribeValue(object value)
        {
            switch (value)
            {
                case null:
                    return null;
                case FunctionCall fc:
                    return "call:" + fc.FunctionName + (string.IsNullOrEmpty(fc.ParameterType) || fc.ParameterType == "None" ? "()" : "(" + fc.ParameterType + ")");
                case FsmEvent e:
                    return "event:" + e.Name;
                case FsmOwnerDefault o:
                    return o.OwnerOption == OwnerDefaultOption.UseOwner ? "owner" : (o.GameObject != null ? DescribeValue(o.GameObject) : null);
                case NamedVariable nv:
                    if (nv.UseVariable) return "var:" + nv.Name;
                    if (nv.IsNone) return null;
                    return Trim(nv.ToString());
                case string str:
                    return Trim(str);
                case Object uo:
                    return uo != null ? Trim(uo.name) : null;
                case IEnumerable list when !(value is string):
                    var items = new System.Collections.Generic.List<string>();
                    foreach (object item in list)
                    {
                        string t = DescribeValue(item);
                        if (t != null) items.Add(t);
                        if (items.Count >= 8) break;
                    }
                    return items.Count > 0 ? "[" + string.Join("; ", items) + "]" : null;
                default:
                    return Trim(value.ToString());
            }
        }

        private static string Trim(string s) =>
            s == null ? null : (s.Length > 60 ? s.Substring(0, 60) + "â€¦" : s);
    }
}
