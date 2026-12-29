using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using RenderStackStructure.Core;
using RenderStackStructure.OutlineStructure;
using UnityEngine;
using CameraType = RenderStackStructure.Data.CameraType;

namespace BetterPerception
{
    internal sealed class ContainerEntry
    {
        public LootableContainer lc;
        public IntPtr ptr;
        public IntPtr rootPtr;
        public Vector3 center;
        public Vector3 min;
        public Vector3 max;
        public List<Renderer> renderers;
        public string name;
    }

    internal static class PerceptionRunner
    {
        private static float _nextScan;
        private static float _nextContainerRefresh;

        private static IntPtr _gwPtr;
        private static IntPtr _stackPtr;
        private static Outline _outline;
        private static OutlineRequest _request;
        private static IntPtr _appliedTargetPtr;
        private static Camera _cam;
        private static CameraType _ct;

        private static bool _loggedRaid;
        private static bool _infoOutlineFound;

        private static List<ContainerEntry> _containers = new List<ContainerEntry>();
        private static bool _containersBuilt;

        private static IntPtr _curPtr;
        private static Dictionary<IntPtr, ContainerEntry> _containerMap = new Dictionary<IntPtr, ContainerEntry>();
        private static List<Renderer> _curRenderers;
        private static float _curDist;
        private static string _curName = "";

        public static void Tick()
        {
            try { DoTick(); }
            catch (Exception ex) { Plugin.Dbg("tick err: " + ex.Message); }
        }

        private static void DoTick()
        {
            if (Plugin.Enabled == null || !Plugin.Enabled.Value)
            {
                if (_curPtr != IntPtr.Zero || _request != null) ClearTarget("disabled");
                return;
            }

            GameWorld gw = null;
            try { if (Singleton<GameWorld>.Instantiated) gw = Singleton<GameWorld>.Instance; } catch { }
            if (gw == null)
            {
                OnLeaveRaid();
                return;
            }
            if (_gwPtr != gw.Pointer)
            {
                _gwPtr = gw.Pointer;
                OnNewRaid();
            }

            float hz = Mathf.Clamp(Plugin.ScanRate.Value, 1f, 30f);
            if (Time.time < _nextScan) return;
            _nextScan = Time.time + 1f / hz;

            RenderStack rs = null;
            try { rs = RenderStackInstance.Instance; } catch { }
            if (rs == null) return;
            if (_stackPtr != rs.Pointer)
            {
                _stackPtr = rs.Pointer;
                _outline = null;
                _request = null;
                _appliedTargetPtr = IntPtr.Zero;
            }
            if (_outline == null) FindOutline(rs);

            Camera cam = null;
            try { cam = Camera.main; } catch { }
            if (cam == null) cam = FindMainCameraFromStack(rs);
            if (cam == null) return;

            CameraType ct = null;
            try { rs.TryGetCameraType(cam, out ct); } catch { }
            if (ct == null)
            {
                try { ct = FindMainCameraType(rs); } catch { }
            }
            _cam = cam;
            _ct = ct;

            Player player = null;
            try { player = gw.MainPlayer; } catch { }
            if (player == null) return;

            SkillManager skills = null;
            try { skills = player.Skills; } catch { }

            float bonus = 0f;
            bool elite = false;
            int plevel = -1;
            if (skills != null)
            {
                try { var fb = skills.PerceptionLootDot; if (fb != null) bonus = fb.Value; } catch { }
                try { var bb = skills.PerceptionEliteNoIdea; if (bb != null) elite = bb.Value; } catch { }
                try { var sk = skills.Perception; if (sk != null) plevel = sk.Level; } catch { }
            }

            // 原版感知形状（InteractionRaycast 反汇编）：普通级 sphereRadius=0.1*(1+buff)、沿视线前扫 1.5m；
            // 精英级 1.1m / 2.35m。整体用 ShapeMultiplier 放大。
            float shapeM = Mathf.Clamp(Plugin.ShapeMultiplier.Value, 0.1f, 200f);
            float sphereR, castDist;
            if (elite)
            {
                sphereR = 1.1f * shapeM;
                castDist = 2.35f * shapeM;
            }
            else
            {
                float frac = 0f;
                if (Plugin.UseSkillBonus.Value && bonus > 0f) frac = bonus > 10f ? bonus / 100f : bonus;
                sphereR = 0.1f * (1f + frac) * shapeM;
                castDist = 1.5f * shapeM;
            }

            if (!_loggedRaid)
            {
                _loggedRaid = true;
                try
                {
                    Plugin.Log?.LogInfo($"[BetterPerception] raid: perception level={plevel} lootDotBuff={bonus} elite={elite} shape=x{shapeM} sphereR={sphereR:F2}m castDist={castDist:F2}m outlineFeature={(_outline != null ? "ok" : "missing")}");
                }
                catch { }
            }

            if (!_containersBuilt && Time.time >= _nextContainerRefresh)
            {
                _nextContainerRefresh = Time.time + 2f;
                RefreshContainers();
                if (_containers.Count > 0) _containersBuilt = true;
            }

            // ① 正在指着的可交互战利品（和按 F 会捡/会开的那个一致）
            TargetPick pick = PickFromInteractable(player);
            if (pick != null)
            {
                _curPtr = pick.ptr;
                _curRenderers = pick.renderers;
                _curName = pick.name;
                _curDist = pick.worldDist;
                ApplyTargetIfNeeded();
                return;
            }

            // ② 范围感知：原版形状（视线前的球形扫掠体积）内的候选里，取屏幕投影离中心最近的那个
            Vector3 camPos, camFwd;
            try { camPos = cam.transform.position; camFwd = cam.transform.forward; } catch { return; }

            int obsMask = 0;
            if (Plugin.BlockLineOfSight != null && Plugin.BlockLineOfSight.Value)
            {
                try { obsMask = GameWorld.LootMaskObstruction; } catch { }
                if (obsMask == 0) obsMask = Physics.DefaultRaycastLayers;
            }

            IntPtr bestPtr = IntPtr.Zero;
            float bestScore = float.MaxValue;
            Vector3 bestPos = Vector3.zero;
            List<Renderer> bestRenderers = null;
            string bestName = "";
            float curScore = float.MaxValue;

            if (Plugin.OutlineContainers.Value)
            {
                for (int i = 0; i < _containers.Count; i++)
                {
                    var ce = _containers[i];
                    if (ce.lc == null || ce.lc.Pointer == IntPtr.Zero) continue;
                    if (!BoxInSenseVolume(ce.min, ce.max, camPos, camFwd, castDist, sphereR)) continue;
                    if (obsMask != 0 && IsOccluded(camPos, ce.min, ce.max, obsMask, ce.rootPtr, ce.ptr)) continue;
                    Consider(cam, camPos, ce.center, ce.ptr, ce.renderers, "cont:" + ce.name,
                        ref bestPtr, ref bestScore, ref bestPos, ref bestRenderers, ref bestName, ref curScore);
                }
            }

            if (Plugin.OutlineItems.Value)
            {
                var items = GetActiveLootItems(gw);
                for (int i = 0; i < items.Count; i++)
                {
                    var li = items[i];
                    if (li == null) continue;
                    string nm = "";
                    try { nm = li.Name; } catch { }
                    if (string.IsNullOrEmpty(nm)) continue;
                    Vector3 p;
                    try { p = li.transform.position; } catch { continue; }

                    var local = ItemRenderers(li);
                    if (local.Count == 0) continue;
                    Vector3 mn, mx;
                    if (!TryUnionBounds(local, out mn, out mx)) { mn = p; mx = p; }
                    if (!BoxInSenseVolume(mn, mx, camPos, camFwd, castDist, sphereR)) continue;
                    if (obsMask != 0 && IsOccluded(camPos, mn, mx, obsMask, li.transform.Pointer, IntPtr.Zero)) continue;
                    Vector3 center = new Vector3((mn.x + mx.x) * 0.5f, (mn.y + mx.y) * 0.5f, (mn.z + mx.z) * 0.5f);
                    Consider(cam, camPos, center, li.transform.Pointer, local, "item:" + nm,
                        ref bestPtr, ref bestScore, ref bestPos, ref bestRenderers, ref bestName, ref curScore);
                }
            }

            if (bestPtr != IntPtr.Zero)
            {
                bool keepCur = false;
                if (_curPtr != IntPtr.Zero && curScore < float.MaxValue)
                {
                    if (bestPtr == _curPtr) keepCur = true;
                    else
                    {
                        float hyst = Mathf.Clamp(Plugin.Hysteresis.Value, 0.1f, 1f);
                        if (bestScore >= curScore * hyst) keepCur = true;
                    }
                }
                if (!keepCur)
                {
                    _curPtr = bestPtr;
                    _curRenderers = bestRenderers;
                    _curName = bestName;
                    try { _curDist = Vector3.Distance(camPos, bestPos); } catch { _curDist = 0f; }
                }
                ApplyTargetIfNeeded();
            }
            else
            {
                if (_curPtr != IntPtr.Zero || _request != null) ClearTarget("out of range");
            }
        }

        private sealed class TargetPick
        {
            public IntPtr ptr;
            public List<Renderer> renderers;
            public string name;
            public float worldDist;
        }

        // 游戏当前指着的交互物（Player.InteractableObject）：是战利品就返回，其它（门等）返回 null
        private static TargetPick PickFromInteractable(Player player)
        {
            InteractableObject io = null;
            try { io = player.InteractableObject; } catch { }
            if (io == null) return null;
            try
            {
                var li = io.TryCast<LootItem>();
                if (li != null)
                {
                    if (Plugin.OutlineItems == null || !Plugin.OutlineItems.Value) return null;
                    string nm = "";
                    try { nm = li.Name; } catch { }
                    if (string.IsNullOrEmpty(nm)) return null;
                    var rs = ItemRenderers(li);
                    if (rs.Count == 0) return null;
                    var tp = new TargetPick();
                    tp.ptr = li.transform.Pointer;
                    tp.renderers = rs;
                    tp.name = "item:" + nm;
                    try { if (_cam != null) tp.worldDist = Vector3.Distance(_cam.transform.position, li.transform.position); } catch { }
                    return tp;
                }
                var lc = io.TryCast<LootableContainer>();
                if (lc != null)
                {
                    if (Plugin.OutlineContainers == null || !Plugin.OutlineContainers.Value) return null;
                    var rs = ContainerRenderersFor(lc);
                    if (rs.Count == 0) return null;
                    var tp = new TargetPick();
                    tp.ptr = lc.transform.Pointer;
                    tp.renderers = rs;
                    string cnm = "";
                    try { cnm = lc.gameObject.name; } catch { }
                    tp.name = "cont:" + cnm;
                    try { if (_cam != null) tp.worldDist = Vector3.Distance(_cam.transform.position, lc.transform.position); } catch { }
                    return tp;
                }
            }
            catch { }
            return null;
        }

        // 原版感知形状：以 origin 为起点沿 fwd 扫 dist 长的胶囊。对象按包围盒算——AABB 膨胀 r 后与线段做 slab 相交
        // （= 碰到物体任意一部分就算，对齐原版 SphereCast 撞碰撞体的效果，而不是只看物体中心点）
        private static bool BoxInSenseVolume(Vector3 min, Vector3 max, Vector3 origin, Vector3 fwd, float dist, float r)
        {
            float tmin = 0f, tmax = dist;
            if (!SlabAxis(origin.x, fwd.x, min.x - r, max.x + r, ref tmin, ref tmax)) return false;
            if (!SlabAxis(origin.y, fwd.y, min.y - r, max.y + r, ref tmin, ref tmax)) return false;
            if (!SlabAxis(origin.z, fwd.z, min.z - r, max.z + r, ref tmin, ref tmax)) return false;
            return tmin <= tmax;
        }

        private static bool SlabAxis(float o, float d, float mn, float mx, ref float tmin, ref float tmax)
        {
            if (d > -1e-6f && d < 1e-6f)
            {
                return o >= mn && o <= mx;
            }
            float t1 = (mn - o) / d;
            float t2 = (mx - o) / d;
            if (t1 > t2) { float tmp = t1; t1 = t2; t2 = tmp; }
            if (t1 > tmin) tmin = t1;
            if (t2 < tmax) tmax = t2;
            return tmin <= tmax;
        }

        // 不穿墙：到包围盒最近点、到物体中心 两条视线都被（非自身的）障碍挡住才算遮挡
        private static bool IsOccluded(Vector3 from, Vector3 min, Vector3 max, int mask, IntPtr ownA, IntPtr ownB)
        {
            float px = Mathf.Clamp(from.x, min.x, max.x);
            float py = Mathf.Clamp(from.y, min.y, max.y);
            float pz = Mathf.Clamp(from.z, min.z, max.z);
            if (!LineBlocked(from, new Vector3(px, py, pz), mask, ownA, ownB)) return false;
            Vector3 center = new Vector3((min.x + max.x) * 0.5f, (min.y + max.y) * 0.5f, (min.z + max.z) * 0.5f);
            return LineBlocked(from, center, mask, ownA, ownB);
        }

        private static bool LineBlocked(Vector3 from, Vector3 to, int mask, IntPtr ownA, IntPtr ownB)
        {
            float dx = to.x - from.x, dy = to.y - from.y, dz = to.z - from.z;
            float dist = Mathf.Sqrt(dx * dx + dy * dy + dz * dz);
            if (dist < 0.05f) return false;
            Vector3 dir = new Vector3(dx / dist, dy / dist, dz / dist);
            Il2CppStructArray<RaycastHit> hits = null;
            try { hits = Physics.RaycastAll(from, dir, dist - 0.05f, mask, QueryTriggerInteraction.Ignore); }
            catch { return false; }
            if (hits == null || hits.Length == 0) return false;
            for (int i = 0; i < hits.Length; i++)
            {
                Collider col = null;
                try { col = hits[i].collider; } catch { }
                if (col == null) continue;
                Transform t = null;
                try { t = col.transform; } catch { }
                if (t != null && (BelongsTo(t, ownA) || BelongsTo(t, ownB))) continue; // 目标自己的碰撞体不算
                return true;
            }
            return false;
        }

        private static bool BelongsTo(Transform t, IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return false;
            int guard = 0;
            while (t != null && guard < 10)
            {
                guard++;
                if (t.Pointer == ptr) return true;
                t = t.parent;
            }
            return false;
        }

        private static void Consider(Camera cam, Vector3 camPos, Vector3 worldPos, IntPtr ptr,
            List<Renderer> renderers, string name,
            ref IntPtr bestPtr, ref float bestScore, ref Vector3 bestPos, ref List<Renderer> bestRenderers, ref string bestName,
            ref float curScore)
        {
            Vector3 vp;
            try { vp = cam.WorldToViewportPoint(worldPos); } catch { return; }
            if (vp.z <= 0.05f) return;
            float dx = vp.x - 0.5f;
            float dy = vp.y - 0.5f;
            float s = Mathf.Sqrt(dx * dx + dy * dy);
            if (ptr == _curPtr && s < curScore) curScore = s;
            if (s < bestScore)
            {
                bestScore = s;
                bestPtr = ptr;
                bestPos = worldPos;
                bestRenderers = renderers;
                bestName = name;
            }
        }

        private static List<LootItem> GetActiveLootItems(GameWorld gw)
        {
            var list = new List<LootItem>();
            try
            {
                var hydra = gw.LootItems;
                if (hydra != null)
                {
                    int n = hydra.Count;
                    for (int i = 0; i < n; i++)
                    {
                        var li = hydra.GetByIndex(i);
                        if (li != null) list.Add(li);
                    }
                }
            }
            catch (Exception ex) { Plugin.Dbg("GetActiveLootItems err: " + ex.Message); }
            return list;
        }

        private static List<Renderer> ItemRenderers(LootItem li)
        {
            var local = new List<Renderer>();
            try
            {
                var rl = li._renderers;
                if (rl != null)
                {
                    for (int k = 0; k < rl.Count; k++)
                    {
                        var r = rl[k];
                        if (r != null && r.enabled && r.gameObject.activeInHierarchy) local.Add(r);
                    }
                }
            }
            catch { }
            return local;
        }

        private static List<Renderer> ContainerRenderersFor(LootableContainer lc)
        {
            try
            {
                IntPtr ptr = lc.transform.Pointer;
                ContainerEntry ce;
                if (_containerMap != null && _containerMap.TryGetValue(ptr, out ce) && ce.renderers != null && ce.renderers.Count > 0)
                    return ce.renderers;
            }
            catch { }
            try { return FindContainerRenderers(lc); } catch { }
            return new List<Renderer>();
        }

        private static void ApplyTargetIfNeeded()
        {
            if (_curPtr == IntPtr.Zero) { ClearTarget("no target"); return; }
            if (_appliedTargetPtr == _curPtr && _request != null) return;
            ShowTarget();
        }

        private static void ShowTarget()
        {
            if (_outline == null) return;
            HideRequest();
            if (_curRenderers == null || _curRenderers.Count == 0) { _appliedTargetPtr = IntPtr.Zero; return; }
            try
            {
                var team = new Il2CppSystem.Collections.Generic.List<Renderer>();
                for (int i = 0; i < _curRenderers.Count; i++)
                {
                    var r = _curRenderers[i];
                    if (r != null) team.Add(r);
                }
                OutlineRequest req = null;
                try
                {
                    var iout = _outline.TryCast<IOutline>();
                    if (iout != null) req = new OutlineRequest(iout);
                }
                catch { }
                if (req == null) req = new OutlineRequest();
                req.Enabled = true;
                if (_ct != null) req.CameraType = _ct;
                req.Team1 = team;
                req.Color1 = new Color(1f, 1f, 1f, 1f);
                try { _outline.Register(req); } catch (Exception ex) { Plugin.Dbg("register threw: " + ex.Message); }
                _request = req;
                _appliedTargetPtr = _curPtr;
                Plugin.Dbg($"outline -> {_curName} d={_curDist:F1}m (renderers={team.Count})");
            }
            catch (Exception ex) { Plugin.Dbg("ShowTarget err: " + ex.Message); }
        }

        private static void HideRequest()
        {
            if (_request != null && _outline != null)
            {
                try { _outline.Unregister(_request); } catch { }
            }
            _request = null;
            _appliedTargetPtr = IntPtr.Zero;
        }

        private static void ClearTarget(string reason)
        {
            bool had = _curPtr != IntPtr.Zero || _request != null;
            _curPtr = IntPtr.Zero;
            _curRenderers = null;
            _curName = "";
            HideRequest();
            if (had) Plugin.Dbg("outline cleared (" + reason + ")");
        }

        private static void OnNewRaid()
        {
            _outline = null;
            _stackPtr = IntPtr.Zero;
            _request = null;
            _appliedTargetPtr = IntPtr.Zero;
            _curPtr = IntPtr.Zero;
            _curRenderers = null;
            _containers = new List<ContainerEntry>();
            _containersBuilt = false;
            _nextScan = 0f;
            _nextContainerRefresh = 0f;
            _loggedRaid = false;
        }

        private static void OnLeaveRaid()
        {
            if (_gwPtr == IntPtr.Zero) return;
            ClearTarget("leave raid");
            _gwPtr = IntPtr.Zero;
            _outline = null;
            _stackPtr = IntPtr.Zero;
            _containers = new List<ContainerEntry>();
            _containersBuilt = false;
            _loggedRaid = false;
        }

        private static void FindOutline(RenderStack rs)
        {
            try
            {
                var fs = rs._features;
                if (fs == null) return;
                var fl = fs._features;
                if (fl == null) return;
                for (int i = 0; i < fl.Count; i++)
                {
                    var f = fl[i];
                    if (f == null) continue;
                    var ob = f as Il2CppObjectBase;
                    if (ob == null) continue;
                    try
                    {
                        var o = ob.TryCast<Outline>();
                        if (o != null)
                        {
                            _outline = o;
                            if (!_infoOutlineFound)
                            {
                                _infoOutlineFound = true;
                                Plugin.Log?.LogInfo("[BetterPerception] Outline feature found");
                            }
                            return;
                        }
                    }
                    catch { }
                }
            }
            catch (Exception ex) { Plugin.Dbg("FindOutline err: " + ex.Message); }
        }

        private static Camera FindMainCameraFromStack(RenderStack rs)
        {
            try
            {
                var rl = rs.Renderers;
                if (rl == null) return null;
                for (int i = 0; i < rl.Count; i++)
                {
                    var cr = rl[i];
                    if (cr == null) continue;
                    try
                    {
                        var t = cr.CameraType;
                        if (t != null && t.name == "MainCamera" && cr.Camera != null) return cr.Camera;
                    }
                    catch { }
                }
            }
            catch { }
            return null;
        }

        private static CameraType FindMainCameraType(RenderStack rs)
        {
            try
            {
                var rl = rs.Renderers;
                if (rl == null) return null;
                for (int i = 0; i < rl.Count; i++)
                {
                    var cr = rl[i];
                    if (cr == null) continue;
                    try
                    {
                        var t = cr.CameraType;
                        if (t != null && t.name == "MainCamera") return t;
                    }
                    catch { }
                }
            }
            catch { }
            return null;
        }

        private static void RefreshContainers()
        {
            var list = new List<ContainerEntry>();
            var map = new Dictionary<IntPtr, ContainerEntry>();
            int skippedState = 0;
            try
            {
                var arr = UnityEngine.Object.FindObjectsOfType(Il2CppType.Of<LootableContainer>(), false);
                if (arr != null)
                {
                    for (int i = 0; i < arr.Length; i++)
                    {
                        var el = arr[i];
                        if (el == null) continue;
                        var lc = el.TryCast<LootableContainer>();
                        if (lc == null) continue;
                        bool initialized = false, hasOwner = false;
                        try { initialized = lc.IsInitialized; } catch { }
                        try { hasOwner = lc.ItemOwner != null; } catch { }
                        if (!initialized || !hasOwner)
                        {
                            skippedState++;
                            if (Plugin.DebugLog != null && Plugin.DebugLog.Value)
                            {
                                string dn = "";
                                try { dn = lc.gameObject.name; } catch { }
                                Plugin.Log?.LogInfo($"[BetterPerception] skip container '{dn}' init={initialized} owner={hasOwner}");
                            }
                            continue;
                        }
                        Transform root = null;
                        try { root = FindContainerVisualRoot(lc); } catch { }
                        if (root == null || root.Pointer == IntPtr.Zero) continue;
                        var rs = new List<Renderer>();
                        try { CollectRenderers(root, rs, new HashSet<IntPtr>()); } catch { }
                        if (rs.Count == 0) continue;
                        Vector3 mn, mx;
                        if (!TryUnionBounds(rs, out mn, out mx))
                        {
                            Vector3 pos2;
                            try { pos2 = lc.transform.position; } catch { continue; }
                            mn = pos2; mx = pos2;
                        }
                        string nm = "";
                        try { nm = lc.gameObject.name; } catch { }
                        var entry = new ContainerEntry();
                        entry.lc = lc;
                        entry.ptr = lc.transform.Pointer;
                        entry.rootPtr = root.Pointer;
                        entry.center = new Vector3((mn.x + mx.x) * 0.5f, (mn.y + mx.y) * 0.5f, (mn.z + mx.z) * 0.5f);
                        entry.min = mn;
                        entry.max = mx;
                        entry.renderers = rs;
                        entry.name = nm;
                        list.Add(entry);
                        map[entry.ptr] = entry;
                    }
                }
            }
            catch (Exception ex) { Plugin.Dbg("RefreshContainers err: " + ex.Message); }
            _containers = list;
            _containerMap = map;
            try
            {
                if (list.Count > 0 || skippedState > 0)
                    Plugin.Log?.LogInfo($"[BetterPerception] containers: usable={list.Count} skippedUnspawned={skippedState}");
            }
            catch { }
        }

        // LootableContainer 组件常挂在盖子/标记子节点上，可见模型在父级；往上爬到“仍只有这一个 lootable”的最高层
        private static Transform FindContainerVisualRoot(LootableContainer lc)
        {
            Transform best = lc.transform;
            Transform cur = lc.transform;
            for (int lvl = 1; lvl <= 4; lvl++)
            {
                Transform p = null;
                try { p = cur.parent; } catch { }
                if (p == null || p.Pointer == IntPtr.Zero) break;
                if (CountLootables(p) != 1) break;
                var probe = new List<Renderer>();
                CollectRenderers(p, probe, new HashSet<IntPtr>());
                if (probe.Count > 32) break;
                cur = p;
                best = p;
            }
            return best;
        }

        private static List<Renderer> FindContainerRenderers(LootableContainer lc)
        {
            var list = new List<Renderer>();
            var root = FindContainerVisualRoot(lc);
            if (root != null) CollectRenderers(root, list, new HashSet<IntPtr>());
            return list;
        }

        private static int CountLootables(Transform t)
        {
            int c = 0;
            try
            {
                if (t.GetComponent(Il2CppType.Of<LootableContainer>()) != null) c++;
                int n = t.childCount;
                for (int i = 0; i < n; i++)
                {
                    var ch = t.GetChild(i);
                    if (ch != null && ch.Pointer != IntPtr.Zero) c += CountLootables(ch);
                }
            }
            catch { }
            return c;
        }

        private static void CollectRenderers(Transform t, List<Renderer> outp, HashSet<IntPtr> seen)
        {
            if (t == null) return;
            try
            {
                var comp = t.GetComponent(Il2CppType.Of<Renderer>());
                var r = comp != null ? comp.TryCast<Renderer>() : null;
                if (r != null && r.enabled && r.gameObject.activeInHierarchy && seen.Add(r.Pointer)) outp.Add(r);
            }
            catch { }
            int n = 0;
            try { n = t.childCount; } catch { }
            for (int i = 0; i < n; i++)
            {
                Transform child = null;
                try { child = t.GetChild(i); } catch { }
                if (child != null && child.Pointer != IntPtr.Zero) CollectRenderers(child, outp, seen);
            }
        }

        private static bool TryUnionBounds(List<Renderer> rs, out Vector3 min, out Vector3 max)
        {
            min = Vector3.zero;
            max = Vector3.zero;
            bool any = false;
            float minX = 0, minY = 0, minZ = 0, maxX = 0, maxY = 0, maxZ = 0;
            for (int i = 0; i < rs.Count; i++)
            {
                var r = rs[i];
                if (r == null) continue;
                try
                {
                    var b = r.bounds;
                    var c = b.center;
                    var e = b.extents;
                    float x0 = c.x - e.x, y0 = c.y - e.y, z0 = c.z - e.z;
                    float x1 = c.x + e.x, y1 = c.y + e.y, z1 = c.z + e.z;
                    if (!any)
                    {
                        minX = x0; minY = y0; minZ = z0;
                        maxX = x1; maxY = y1; maxZ = z1;
                        any = true;
                    }
                    else
                    {
                        if (x0 < minX) minX = x0; if (x1 > maxX) maxX = x1;
                        if (y0 < minY) minY = y0; if (y1 > maxY) maxY = y1;
                        if (z0 < minZ) minZ = z0; if (z1 > maxZ) maxZ = z1;
                    }
                }
                catch { }
            }
            if (!any) return false;
            min = new Vector3(minX, minY, minZ);
            max = new Vector3(maxX, maxY, maxZ);
            return true;
        }
    }
}
