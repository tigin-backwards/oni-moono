using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace OniMoono.Engine
{
    /// GameObject/component creation, activation and destruction with Unity's player semantics.
    ///
    /// - Awake runs once per behavior, when its GameObject first becomes active in the
    ///   hierarchy (also for disabled behaviors). Objects outside scenes (prefab assets) never
    ///   become active in the hierarchy and are never Awakened.
    /// - OnEnable/OnDisable bracket the "active and enabled" state: GameObject active in the
    ///   hierarchy and Behaviour.enabled.
    /// - Start runs once, before the behavior's first Update, in the next Start phase.
    /// - Activation sets the active flags of the whole subtree first, then runs Awake/OnEnable
    ///   per component in hierarchy pre-order; deactivation clears the flags, then runs OnDisable
    ///   in the same order.
    /// - Destroy is deferred to the player loop's next destruction point (after the fixed steps,
    ///   after the Update pass, after LateUpdate); DestroyImmediate is synchronous.
    ///   OnDestroy runs only for behaviors whose Awake ran.
    internal static class Lifecycle
    {
        // ---- Creation ----

        public static void CreateGameObject(GameObject managed, string name, Type[] components)
        {
            var native = managed;
            native.Name = name ?? "";
            managed.BindAsGameObject();
            AttachTransform(native, typeof(Transform));
            var scene = Scenes.Active;
            if (scene != null)
            {
                native.Scene = scene;
                Scenes.AddRoot(scene, native);
                native.ActiveInHierarchy = true;
            }
            if (components != null)
                foreach (var t in components) AddComponent(native, t);
        }

        /// Creates the GameObject's Transform (or RectTransform) as component 0.
        static Transform AttachTransform(GameObject go, Type transformType)
        {
            var t = (Transform)Object.ConstructComponent(transformType, ComponentNatives.Create(transformType), new ComponentInit(go));
            go.Transform = t;
            go.Components = [t];
            return t;
        }

        public static Component AddComponent(GameObject go, Type type)
        {
            Platform.MainThreadPump.Maybe();
            if (type == null)
            {
                Debug.LogError("AddComponent with a null type");
                return null;
            }
            if (!typeof(Component).IsAssignableFrom(type))
            {
                Debug.LogError($"AddComponent asking for invalid type \"{type.FullName}\"");
                return null;
            }
            if (type.IsAbstract || type.IsInterface || type.ContainsGenericParameters)
            {
                Debug.LogError($"Cannot add component of type '{type.Name}' because it is abstract.");
                return null;
            }
            // The refusals below are the player's own messages: LogType.Log, no stack trace
            // (measured: UnityProbe's "add component refusals").
            if (typeof(Transform).IsAssignableFrom(type))
            {
                // A RectTransform replaces a plain Transform in place and a Transform replaces a
                // RectTransform, even under components that require one; the same type again fails.
                if (go.Components[0].GetType() != type) return ConvertTransform(go, type);
                RefuseSameType(go, type);
                return null;
            }
            if (SingleInstance.Contains(type) && Components.First(go, type) != null)
            {
                RefuseSameType(go, type);
                return null;
            }
            if (DisallowedBy(go, type) is var (declaring, existing))
            {
                var message = $"Can't add '{type.Name}' to {go.Name} because a '{existing.GetType().Name}' is already added to the game object!";
                if (existing.GetType() != declaring) message += $"\nA GameObject can only contain one '{declaring.Name}' component.";
                EngineLog.Message(LogType.Log, message, "");
                return null;
            }

            // Required components first, recursively.
            foreach (RequireComponent rc in type.GetCustomAttributes(typeof(RequireComponent), true))
                foreach (var req in new[] { rc.m_Type0, rc.m_Type1, rc.m_Type2 })
                    if (req != null && Components.First(go, req) == null)
                    {
                        if (typeof(Transform).IsAssignableFrom(req)) AddComponent(go, req);
                        else if (!AddComponent(go, req)) return null;
                    }

            var component = CreateComponent(go, type);
            component.EngineReset();
            if (go.ActiveInHierarchy) AwakeAndEnable(component);
            return component;
        }

        /// Engine components a GameObject holds at most one of, measured one by one (an
        /// AudioSource or a collider may repeat). The player also refuses components that conflict
        /// with others (a SpriteRenderer beside a MeshRenderer, 2D physics beside 3D); not here.
        static readonly HashSet<Type> SingleInstance =
        [
            typeof(Camera), typeof(Canvas), typeof(CanvasGroup), typeof(CanvasRenderer), typeof(MeshFilter),
            typeof(MeshRenderer), typeof(SpriteRenderer), typeof(LineRenderer), typeof(Light), typeof(Rigidbody),
            typeof(Rigidbody2D), typeof(Animator), typeof(Animation), typeof(ParticleSystem),
            typeof(ParticleSystemRenderer),
        ];

        static void RefuseSameType(GameObject go, Type type) =>
            EngineLog.Message(LogType.Log, $"Can't add component '{type.Name}' to {go.Name} because such a component is already added to the game object!", "");

        /// The class whose [DisallowMultipleComponent] refuses TYPE here, and the component in the
        /// way. The attribute covers the class declaring it and its subclasses, so the most basic
        /// declaring class decides; the second line of the message names it.
        static (Type declaring, Component existing)? DisallowedBy(GameObject go, Type type)
        {
            Type declaring = null;
            for (var t = type; t != null && t != typeof(Component); t = t.BaseType)
                if (t.IsDefined(typeof(DisallowMultipleComponent), false)) declaring = t;
            if (declaring == null) return null;
            foreach (var c in go.Components)
                if (declaring.IsInstanceOfType(c)) return (declaring, c);
            return null;
        }

        /// Constructs a component and appends it to the GameObject (no lifecycle calls).
        public static Component CreateComponent(GameObject go, Type type)
        {
            var native = ComponentNatives.Create(type);
            var init = new ComponentInit(go);
            if (typeof(MonoBehaviour).IsAssignableFrom(type))
            {
                init.Script = ScriptInfo.Get(type);
                init.ExecutionOrder = init.Script.ExecutionOrder;
            }
            var component = Object.ConstructComponent(type, native, in init);
            var comps = go.Components;
            var grown = new Component[comps.Length + 1];
            Array.Copy(comps, grown, comps.Length);
            grown[^1] = component;
            go.Components = grown;
            if (go.Transform is not null) Hierarchy.Touch(go.Transform);
            return component;
        }

        /// Replaces the GameObject's Transform with one of TYPE (Transform or RectTransform), keeping
        /// its local placement and its place in the hierarchy.
        static Component ConvertTransform(GameObject go, Type type)
        {
            var old = (Transform)go.Components[0];
            var oldNative = old.TransformNative;
            var native = (Transform)Object.ConstructComponent(type, ComponentNatives.Create(type), new ComponentInit(go));
            native.LocalPosition = oldNative.LocalPosition;
            native.LocalRotation = oldNative.LocalRotation;
            native.LocalScale = oldNative.LocalScale;
            native.Parent = oldNative.Parent;
            native.SetChildren(oldNative.Children.ToArray());
            foreach (var child in native.Children) child.Parent = native;
            native.Parent?.ReplaceChild(oldNative, native);
            UI.TextScaleWatch.Moved(oldNative, native);
            var transform = native;
            var comps = (Component[])go.Components.Clone();
            comps[0] = transform;
            go.Transform = native;
            go.Components = comps;
            Hierarchy.Touch(native);
            foreach (var c in comps) c.ForgetTransform();
            old.Unbind();
            native.MarkDirty(false);
            return transform;
        }

        // ---- Activation ----

        public static bool ParentActive(GameObject go)
        {
            var parent = go.Transform.Parent;
            return parent is not null ? parent.GameObject.ActiveInHierarchy : go.Scene != null;
        }

        public static void SetActive(GameObject go, bool value)
        {
            if (go.ActiveSelf == value) return;
            go.ActiveSelf = value;
            UpdateActiveInHierarchy(go);
        }

        /// Recomputes activeInHierarchy for a subtree after its activeSelf, parent or scene
        /// changed, and runs the resulting lifecycle callbacks.
        public static void UpdateActiveInHierarchy(GameObject go)
        {
            Hierarchy.Touch(go.Transform);
            ApplyActive(go, go.ActiveSelf && ParentActive(go));
        }

        static void ApplyActive(GameObject go, bool now)
        {
            if (now == go.ActiveInHierarchy) return;
            var changed = ScratchList<GameObject>.Rent();
            try
            {
                ApplyActive(go, now, changed);
            }
            finally
            {
                ScratchList<GameObject>.Return(changed);
            }
        }

        static void ApplyActive(GameObject go, bool now, List<GameObject> changed)
        {
            if (now)
            {
                SetFlags(go, true, changed);
                ReapplyDrivenOnActivation(go.Transform, changed);
                AwakeAndEnableAll(changed);
            }
            else
            {
                CollectActive(go, changed);
                ReapplyDrivenOnActivation(go.Transform, changed);
                DeactivateTree(go);
            }
        }

        static void CollectActive(GameObject go, List<GameObject> active)
        {
            if (!go.ActiveInHierarchy) return;
            active.Add(go);
            foreach (var child in go.Transform.Children) CollectActive(child.GameObject, active);
        }

        /// Leaves the active state, as Unity's player does on SetActive(false) and on destruction
        /// (measured, UnityProbe PROBE_SCENARIO=deactorder): an object's activeInHierarchy turns
        /// false when the walk reaches it, its children are walked, and only then do its own
        /// OnDisables run (children first). So while one object's OnDisable runs, its later
        /// siblings and their subtrees still read activeInHierarchy true, and an OnDisable that
        /// deactivates one of them disables it there and then (the walk then skips it).
        /// DetailCollapsableLabel.OnDisable hides its content rows, later siblings, only while
        /// they still read active (issue #23).
        static void DeactivateTree(GameObject go)
        {
            if (!go.ActiveInHierarchy) return;
            go.ActiveInHierarchy = false;
            foreach (var child in go.Transform.Children)
                if (child.GameObject.ActiveSelf && ReferenceEquals(child.Parent, go.Transform)) DeactivateTree(child.GameObject);
            foreach (var c in go.Components)
                if (c.Alive) Disable(c);
            StopCoroutinesOn(go);
        }

        /// RectTransform.reapplyDrivenProperties for every RectTransform whose activeInHierarchy
        /// just changed, children before their parent, before any OnEnable or OnDisable (measured
        /// in the original, UnityProbe PROBE_SCENARIO=childactive). No dimension message is sent.
        /// uGUI's LayoutRebuilder listens and marks the layout around each one, which is how a
        /// layout group re-lays out when a child without a Graphic or layout element appears or
        /// disappears (the build menu's search results).
        static void ReapplyDrivenOnActivation(Transform t, List<GameObject> changed)
        {
            if (changed.Count == 0) return;
            var set = changed.Count == 1 ? null : new HashSet<GameObject>(changed, ReferenceEqualityComparer.Instance);
            void PostOrder(Transform n)
            {
                foreach (var child in n.Children)
                    if (set != null && set.Contains(child.GameObject)) PostOrder(child);
                if (n is RectTransform rt && rt.Alive && !n.GameObject.Destroyed)
                {
                    try { UnityEngine.RectTransform.SendReapplyDrivenProperties(rt); }
                    catch (Exception e) { Debug.LogException(e); }
                }
            }
            PostOrder(t);
        }

        /// Awake/OnEnable for objects that just became active (scene load, Instantiate,
        /// SetActive): engine components first, then scripts in script execution order, hierarchy
        /// order within an order. A component whose GameObject an earlier callback deactivated
        /// is skipped.
        public static void AwakeAndEnableAll(List<GameObject> activated)
        {
            var scripts = ScratchList<(Component c, int order, int seq)>.Rent();
            try
            {
                AwakeAndEnableAll(activated, scripts);
            }
            finally
            {
                ScratchList<(Component c, int order, int seq)>.Return(scripts);
            }
        }

        static void AwakeAndEnableAll(List<GameObject> activated, List<(Component c, int order, int seq)> scripts)
        {
            int seq = 0;
            foreach (var g in activated)
                foreach (var c in g.Components)
                {
                    if (c is MonoBehaviour mb) scripts.Add((mb, mb.Alive ? mb.EngineExecutionOrder : 0, seq++));
                    else if (g.ActiveInHierarchy && c.Alive) AwakeAndEnable(c);
                }
            scripts.Sort((a, b) => a.order != b.order ? a.order.CompareTo(b.order) : a.seq.CompareTo(b.seq));
            foreach (var (c, _, _) in scripts)
                if (c.Alive && c.EngineGameObject.ActiveInHierarchy) AwakeAndEnable(c);
        }

        static void SetFlags(GameObject go, bool active, List<GameObject> changed)
        {
            bool now = active && go.ActiveSelf;
            if (now == go.ActiveInHierarchy) return;
            go.ActiveInHierarchy = now;
            changed.Add(go);
            foreach (var child in go.Transform.Children) SetFlags(child.GameObject, now, changed);
        }

        /// Awake (once) and OnEnable (if enabled) for a component whose GameObject is active.
        ///
        /// When an Awake destroys its GameObject while the object activates (the game's
        /// PlantBranch does, from KPrefabID's Awake, for a branch whose cell is taken: issue #45),
        /// that behavior is not enabled after its Awake, and the behaviors not awake yet, the
        /// object's and its direct children's, still get Awake, reporting enabled = false, and
        /// nothing else: none of them gets OnEnable or Start, and each gets OnDestroy at the
        /// destruction (measured in Unity's player, UnityProbe's PROBE_SCENARIO=awakedestroy). So
        /// do the behaviors of an object destroyed while inactive and activated before its
        /// destruction (the same probe).
        public static void AwakeAndEnable(Component c)
        {
            if (!c.Alive) return;
            if (c is Behaviour bn)
            {
                if (!bn.EngineAwakeCalled)
                {
                    bn.EngineAwakeCalled = true;
                    // Start is queued when activation begins, before Awake (measured in Unity's
                    // player): objects an Awake creates start after their creator, although they
                    // are enabled first. A behavior that Awake leaves disabled is skipped when the
                    // queue runs and queued again when enabled.
                    // Its place among the update callbacks is taken then too: a component that an
                    // Awake adds (the game's MyCmpAdd) is enabled before the component adding it,
                    // and updates after it (UnityProbe scenario 19).
                    bool reserved = bn.EngineScript != null && bn.EngineEnabledSelf && !bn.EngineDestroyPending;
                    if (reserved)
                    {
                        if (!bn.EngineStartCalled && !bn.EngineStartPending) BehaviourManager.ScheduleStart(bn);
                        BehaviourManager.Register(bn);
                    }
                    c.EngineAwake();
                    bn.EngineInAwake = true;
                    bool threw;
                    try
                    {
                        threw = bn.EngineScript?.Awake != null && !TryInvoke(bn.EngineScript.Awake, (MonoBehaviour)c);
                    }
                    finally
                    {
                        bn.EngineInAwake = false;
                    }
                    // An Awake that throws leaves its behavior disabled, with an OnDisable although
                    // it had no OnEnable; enabling it later runs OnEnable and Start as for any
                    // (measured in Unity's player, UnityProbe's PROBE_SCENARIO=u60, AW lines).
                    if (threw && bn.EngineEnabledSelf && !bn.EngineDestroyPending && c.Alive)
                    {
                        bn.EngineEnabledSelf = false;
                        if (bn.EngineScript?.OnDisable != null) Invoke(bn.EngineScript.OnDisable, (MonoBehaviour)c);
                    }
                    if (!c.Alive || !c.EngineGameObject.ActiveInHierarchy)
                    {
                        if (reserved && !bn.EngineActiveAndEnabled) BehaviourManager.Unregister(bn);
                        return;
                    }
                    if (bn.EngineEnabledSelf && !bn.EngineDestroyPending) Enable(bn);
                    if (reserved && !bn.EngineActiveAndEnabled) BehaviourManager.Unregister(bn); // disabled or destroyed by Awake
                    return;
                }
                if (bn.EngineEnabledSelf && !bn.EngineDestroyPending) Enable(bn);
            }
            else
            {
                if (c.EngineDestroyPending) return;
                if (!c.EngineAwakeCalledForComponent)
                {
                    c.EngineAwakeCalledForComponent = true;
                    c.EngineAwake();
                }
                c.EngineEnableRan = true;
                c.EngineOnEnable(); // components that are not Behaviours: each activation
            }
        }

        public static void Enable(Behaviour bn)
        {
            if (bn.EngineActiveAndEnabled) return;
            bn.EngineActiveAndEnabled = true;
            Hierarchy.Touch(bn.EngineGameObject.Transform);
            bn.EngineOnEnable();
            var script = bn.EngineScript;
            if (script != null)
            {
                if (script.OnEnable != null) Invoke(script.OnEnable, (MonoBehaviour)bn);
                if (!bn.EngineActiveAndEnabled) return; // disabled again by OnEnable
                BehaviourManager.Register(bn);
                if (!bn.EngineStartCalled && !bn.EngineStartPending) BehaviourManager.ScheduleStart(bn);
            }
        }

        public static void Disable(Component c)
        {
            if (!c.Alive) return;
            if (c is not Behaviour bn)
            {
                if (c.EngineEnableRan)
                {
                    c.EngineEnableRan = false;
                    c.EngineOnDisable(); // non-Behaviours: deactivation
                }
                return;
            }
            if (!bn.EngineActiveAndEnabled) return;
            bn.EngineActiveAndEnabled = false;
            Hierarchy.Touch(bn.EngineGameObject.Transform);
            if (bn.EngineScript != null) BehaviourManager.Unregister(bn);
            c.EngineOnDisable();
            if (bn.EngineScript?.OnDisable != null)
            {
                if (!QuitStats.On) Invoke(bn.EngineScript.OnDisable, (MonoBehaviour)c);
                else
                {
                    long start = QuitStats.Now;
                    Invoke(bn.EngineScript.OnDisable, (MonoBehaviour)c);
                    long took = QuitStats.Now - start;
                    QuitStats.DisableTicks += took;
                    QuitStats.Disables++;
                    QuitStats.Script(c.GetType(), "OnDisable", took);
                }
            }
        }

        /// Coroutines stop when their GameObject is deactivated (not when the behavior is disabled).
        static void StopCoroutinesOn(GameObject go)
        {
            foreach (var c in go.Components)
                if (c is MonoBehaviour mb && mb.Alive && mb.EngineCoroutines is { Count: > 0 })
                    Coroutines.StopAll(mb);
        }

        public static void Invoke(Action<MonoBehaviour> message, MonoBehaviour target)
        {
            try
            {
                message(target);
            }
            catch (Exception e)
            {
                LogFromMessage(e, message, target);
            }
        }

        /// Logs an exception that left a script's message. Its trace may lack the message's
        /// frame: the JIT makes a call right before `ret` a tail call (D41), which Mono never
        /// does, so the trace names the message for it (LogTraces.FromMessage).
        static void LogFromMessage(Exception e, Delegate message, MonoBehaviour target)
        {
            LogTraces.FromMessage(e, ScriptInfo.MethodOf(message));
            try { Debug.LogException(e, target); }
            finally { LogTraces.FromMessage(null, null); }
        }

        /// Invoke for a message with two arguments (OnRenderImage), without a closure around them.
        public static void Invoke<TA, TB>(Action<MonoBehaviour, TA, TB> message, MonoBehaviour target, TA a, TB b)
        {
            try
            {
                message(target, a, b);
            }
            catch (Exception e)
            {
                Debug.LogException(e, target);
            }
        }

        /// Invoke, telling whether the message returned without an exception.
        static bool TryInvoke(Action<MonoBehaviour> message, MonoBehaviour target)
        {
            try
            {
                message(target);
                return true;
            }
            catch (Exception e)
            {
                LogFromMessage(e, message, target);
                return false;
            }
        }

        // ---- Destruction ----

        static readonly List<Object> pendingDestroy = new();
        static readonly List<(Object obj, float time)> timedDestroy = new();

        public static void ScheduleDestroy(Object obj, float delay)
        {
            if (!obj.Alive) return;
            if (delay > 0f)
            {
                timedDestroy.Add((obj, Time.time + delay));
                return;
            }
            if (obj.EngineDestroyRequested) return;
            obj.EngineDestroyRequested = true;
            pendingDestroy.Add(obj);
            DisableForDestroy(obj);
        }

        /// Destroy disables part of what it will destroy at once (OnDisable now, OnDestroy at the
        /// next destruction point), as observed in Unity's player: the behaviors of the GameObject and
        /// of its direct children, or the one component. Until destruction they report
        /// enabled = false and activation does not enable them again, while the GameObjects keep
        /// their active flags. Deeper descendants stay enabled until the destruction itself.
        static void DisableForDestroy(Object obj)
        {
            switch (obj)
            {
                case GameObject go:
                    var native = go;
                    DisableComponentsForDestroy(native);
                    foreach (var child in native.Transform.Children) DisableComponentsForDestroy(child.GameObject);
                    break;
                case Transform:
                    break; // refused at destruction
                case Component c when c.Alive:
                    c.EngineDestroyPending = true;
                    if (c is Behaviour) Disable(c);
                    break;
            }
        }

        static void DisableComponentsForDestroy(GameObject g)
        {
            foreach (var c in g.Components)
                if (c.Alive)
                {
                    c.EngineDestroyPending = true;
                    if (c is Behaviour bn)
                    {
                        if (bn.EngineInAwake) DisableInAwake(bn);
                        else Disable(c);
                    }
                }
        }

        /// A behavior whose Awake destroys its GameObject gets OnDisable then, although it had
        /// no OnEnable (measured in Unity's player, UnityProbe's PROBE_SCENARIO=awakedestroy). That
        /// a disabled one gets none is only a guard, not measured.
        static void DisableInAwake(Behaviour bn)
        {
            if (!bn.EngineEnabledSelf || bn.EngineActiveAndEnabled) { Disable(bn); return; }
            if (bn.EngineScript?.OnDisable != null) Invoke(bn.EngineScript.OnDisable, (MonoBehaviour)bn);
        }

        /// Carries out the Destroy requests made so far: the player loop calls it after the fixed
        /// steps, after the Update pass and after LateUpdate (PlayerLoop.RunFrame). Destroy called
        /// by the callbacks it runs (an OnDestroy destroying another object) waits for the next
        /// of these points, as in Unity's player (UnityProbe destroycascade): after LateUpdate
        /// for a request made after the Update pass, and for one made after LateUpdate, after
        /// the next frame's first fixed step or, without one, its Update pass. A critter dying in
        /// U60's Disease overlay destroys its ResourceVisualizer from OnDestroy; carried out in
        /// the same pass, its child was always gone by the next Game.Update, whose
        /// CellChangeMonitor then threw on the child's KObject (in the original only when a
        /// fixed step comes first, UnityProbe cellchangecrash). DRAIN (the quit) carries out
        /// every request, those made meanwhile too.
        public static void ProcessDestroyQueue(bool drain = false)
        {
            float now = Time.time;
            for (int i = timedDestroy.Count - 1; i >= 0; i--)
            {
                if (timedDestroy[i].time > now) continue;
                var obj = timedDestroy[i].obj;
                timedDestroy.RemoveAt(i);
                ScheduleDestroy(obj, 0f);
            }
            do
            {
                if (pendingDestroy.Count == 0) return;
                var batch = pendingDestroy.ToArray();
                pendingDestroy.Clear();
                foreach (var obj in batch) DestroyNow(obj);
            }
            while (drain);
        }

        /// How many Destroy requests wait now: a mark for ProcessDestroyQueueBefore.
        public static int DestroyMark => pendingDestroy.Count;

        /// The destruction point after the Update pass, which follows the pass of pending Starts
        /// after Update: carries out the requests made before MARK (in Update and in the Starts
        /// the Update pass ran) and the timed ones due, as ProcessDestroyQueue does. A request a
        /// Start of that pass made waits for the point after LateUpdate, as in Unity's player
        /// (UnityProbe startpassdestroy, ARCHITECTURE D67, "Destroy from the Starts after
        /// Update"): a save that fails to load spawns its loaded starmap inventories there, they
        /// destroy themselves, and App.LateUpdate's Game.StopBE must still find them (#130).
        public static void ProcessDestroyQueueBefore(int mark)
        {
            if (mark >= pendingDestroy.Count)
            {
                ProcessDestroyQueue();
                return;
            }
            int made = pendingDestroy.Count;
            float now = Time.time;
            for (int i = timedDestroy.Count - 1; i >= 0; i--)
            {
                if (timedDestroy[i].time > now) continue;
                var obj = timedDestroy[i].obj;
                timedDestroy.RemoveAt(i);
                ScheduleDestroy(obj, 0f);
            }
            int due = pendingDestroy.Count - made;
            if (mark == 0 && due == 0) return;
            var batch = new Object[mark + due];
            pendingDestroy.CopyTo(0, batch, 0, mark);
            pendingDestroy.CopyTo(made, batch, mark, due);
            pendingDestroy.RemoveRange(made, due);
            pendingDestroy.RemoveRange(0, mark);
            foreach (var obj in batch) DestroyNow(obj);
        }

        /// Destroys OBJ now. A scene's unload passes `unloading`: its roots keep their active flag
        /// (not measured there), where Destroy and DestroyImmediate clear it.
        public static void DestroyNow(Object obj, bool unloading = false)
        {
            if (!obj.Alive || obj.EngineDestroyed) return;
            switch (obj)
            {
                case GameObject go:
                    DestroyGameObject(go, unloading);
                    break;
                case Transform:
                    Debug.LogError("Destroying the transform component is not permitted. Destroy the GameObject instead.");
                    obj.EngineDestroyRequested = false;
                    break;
                case Component c:
                    DestroyComponent(c, detach: true);
                    break;
                case ScriptableObject so:
                    obj.EngineDestroyed = true;
                    ScriptableObjectLifecycle.Destroy(so);
                    obj.EngineOnDestroy();
                    obj.Unbind();
                    break;
                default:
                    obj.EngineDestroyed = true;
                    obj.EngineOnDestroy();
                    obj.Unbind();
                    break;
            }
        }

        static void DestroyGameObject(GameObject go, bool unloading)
        {
            var t = go.Transform;
            // 0. The destroyed object itself turns inactive (activeSelf false) before its
            //    subtree's OnDisable and OnDestroy; its descendants keep their own flags (measured
            //    in the original player, UnityProbe's destroyflags: Destroy and DestroyImmediate,
            //    of an active object, an inactive one and one under an inactive parent).
            //    KMonoBehaviour.OnDestroy releases its KObject's event system only when it sees
            //    activeSelf false.
            if (!unloading) go.ActiveSelf = false;
            // 1. Leave the active state: OnDisable for what is still enabled, deepest objects
            //    first (as Unity's player orders it when destroying).
            if (go.ActiveInHierarchy) DeactivateForDestroy(go);
            // 2. OnDestroy for the subtree, still under its parent: an object destroyed in a
            //    storage keeps its world position (and cell) in OnDestroy. The original keeps it:
            //    a colony whose fish feeders hold pearls logs "World has been destroyed before
            //    prioritizable Pearl" in OnDestroy on ours and never on the original (#194).
            // 3. Detach from parent or scene; the parent's child list changed (measured in the
            //    original player, for Destroy and DestroyImmediate). Then release the subtree.
            DestroySubtree(go, DetachDestroyed);
        }

        static void DetachDestroyed(GameObject go)
        {
            var t = go.Transform;
            var parent = t.Parent;
            if (parent is not null)
            {
                Hierarchy.RemoveChild(parent, t);
                Messages.SendToComponents(parent.GameObject, s => s.OnTransformChildrenChanged);
            }
            else if (go.Scene != null) Scenes.RemoveRoot(go.Scene, go);
        }

        static void DeactivateForDestroy(GameObject go) => DeactivateTree(go);

        /// OnDestroy for every component of the subtree first, then the objects are released:
        /// while the callbacks run, every object of the subtree is still alive (OnDestroy code
        /// looks up sibling components, as in Unity).
        static void DestroySubtree(GameObject root, Action<GameObject> detach = null)
        {
            var released = ScratchList<Object>.Rent();
            void Callbacks(GameObject go)
            {
                if (go.Destroyed) return;
                go.Destroyed = true;
                foreach (var c in go.Components)
                    if (c.Alive && !c.EngineDestroyed)
                    {
                        DestroyComponent(c, detach: false, unbind: false);
                        released.Add(c);
                    }
                foreach (var child in go.Transform.Children) Callbacks(child.GameObject);
                released.Add(go.Managed);
                if (QuitStats.On) QuitStats.GameObjects++;
            }
            Callbacks(root);
            // A component an OnDestroy added to an object of the subtree goes with it, released
            // before its object (not measured in the original; an object left alive on a
            // destroyed GameObject would have no transform once that is released).
            var added = ScratchList<Object>.Rent();
            for (bool more = true; more;)
            {
                more = false;
                foreach (var o in released)
                    if (o is GameObject go)
                        foreach (var c in go.Components)
                            if (c.Alive && !c.EngineDestroyed)
                            {
                                DestroyComponent(c, detach: false, unbind: false);
                                added.Add(c);
                                more = true;
                            }
            }
            detach?.Invoke(root);
            long releasing = QuitStats.On ? QuitStats.Now : 0;
            foreach (var o in added) o.Unbind();
            ScratchList<Object>.Return(added);
            foreach (var o in released) o.Unbind();
            if (QuitStats.On) QuitStats.ReleaseTicks += QuitStats.Now - releasing;
            ScratchList<Object>.Return(released);
        }

        static void DestroyComponent(Component c, bool detach, bool unbind = true)
        {
            c.EngineDestroyed = true;
            if (c is Behaviour bn)
            {
                Disable(c);
                if (c is MonoBehaviour mb)
                {
                    if (mb.EngineCoroutines is { Count: > 0 }) Coroutines.StopAll(mb);
                    BehaviourManager.CancelStart(bn);
                    if (bn.EngineAwakeCalled && bn.EngineScript?.OnDestroy != null)
                    {
                        if (!QuitStats.On) Invoke(bn.EngineScript.OnDestroy, mb);
                        else
                        {
                            long start = QuitStats.Now;
                            Invoke(bn.EngineScript.OnDestroy, mb);
                            long took = QuitStats.Now - start;
                            QuitStats.DestroyTicks += took;
                            QuitStats.Destroys++;
                            QuitStats.Script(c.GetType(), "OnDestroy", took);
                        }
                    }
                }
            }
            if (!QuitStats.On) c.EngineOnDestroy();
            else
            {
                long start = QuitStats.Now;
                c.EngineOnDestroy();
                QuitStats.EngineTicks += QuitStats.Now - start;
                QuitStats.Components++;
            }
            if (detach)
            {
                var go = c.EngineGameObject;
                var comps = go.Components;
                int index = ByReference.IndexOf(comps, c);
                if (index >= 0)
                {
                    var shrunk = new Component[comps.Length - 1];
                    Array.Copy(comps, 0, shrunk, 0, index);
                    Array.Copy(comps, index + 1, shrunk, index, comps.Length - index - 1);
                    go.Components = shrunk;
                    Hierarchy.Touch(go.Transform);
                }
            }
            if (unbind) c.Unbind();
        }
    }

    /// Lists for one lifecycle walk, kept for the next one: activation and
    /// destruction run continuously as the game spawns and removes objects, and each walk made
    /// its lists anew. A walk that runs game code (Awake, OnEnable, OnDestroy) can start another
    /// walk, which takes another list. Lists grown large are dropped rather than kept.
    internal static class ScratchList<T>
    {
        // Per thread: the lifecycle is the main thread's, but a mod that breaks that rule gets
        // lists of its own thread rather than a corrupted pool.
        [System.ThreadStatic] static Stack<List<T>> free;

        public static List<T> Rent() => free is { Count: > 0 } f ? f.Pop() : new List<T>();

        public static void Return(List<T> list)
        {
            free ??= new Stack<List<T>>();
            if (list.Capacity > 4096 || free.Count >= 8) return;
            list.Clear();
            free.Push(list);
        }
    }
}
