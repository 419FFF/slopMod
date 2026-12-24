using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace SlopMod
{
    /// <summary>
    /// Keeps the game camera locked onto the player - including while the player is falling out of the
    /// world.
    ///
    /// The gameplay camera is a Cinemachine rig that frames a <c>CinemachineTargetGroup</c>. That group's
    /// members are the players' own transforms (<c>PlayerController.m_cameraTransform</c> is just
    /// <c>gameObject.transform</c>), and <c>CameraManager.CheckPlayerRoomPosition</c> adds / removes a
    /// player depending on the ROOM they are in. Leaving the current room - which is what falling out of
    /// bounds looks like to the game - takes the player out of the group, so the camera stays behind and
    /// the "player is lost" recovery (<c>PlayerMovementKinematic.WaitToMovePlayer</c>, which also calls
    /// <c>RemoveMember</c>) takes over. The vertical axis is no better off: the authored framing logic
    /// holds / lerps the target height, so a fast fall leaves the player behind the camera.
    ///
    /// While this option is on, every frame:
    ///   * the player is put back into the target group when the game has dropped them, and
    ///   * the player's member gets a dominant weight, so the group centre - what the camera actually
    ///     frames, vertical axis included - sits on that player whatever else is in the group;
    ///   * if the active virtual camera follows a plain transform rather than the group (the custom /
    ///     activity camera targets do), that transform is moved onto the player instead;
    ///   * every bit of smoothing on the active camera (position damping, aim damping, framing dead zone)
    ///     is held at zero, which is what removes the lag.
    ///
    /// It deliberately does NOT move the camera itself: an earlier version also dragged the camera onto
    /// the player after Cinemachine had placed it, and because the game's framing then pulled it straight
    /// back, the two views alternated every frame. That artefact is now its own opt-in mode,
    /// <see cref="DoubleVision"/>; the lock stays on the game's own framing and only removes the lag.
    ///
    /// Everything Cinemachine is reached by name and used through reflection (its assembly is not
    /// referenced at compile time, same as <see cref="FreeCam"/>), and the option stays out of the way
    /// while the debug freecam owns the camera. Switching it off restores the weight the game uses for
    /// the first player, and removes the group member again if this mod was the one that added it.
    /// </summary>
    internal sealed class PlayerCameraFollow : MonoBehaviour
    {
        internal static PlayerCameraFollow Instance { get; private set; }

        // The game gives the first player 0.4 and every other player 0.2, so any large weight makes the
        // group centre effectively sit on this player. The radius is the one CameraManager uses.
        private const float FocusWeight = 1000f;
        private const float FirstPlayerWeight = 0.4f;
        private const float MemberRadius = 4f;

        // Cinemachine bodies and aims smooth position / rotation with these, and a framing transposer only
        // reacts once the target leaves its dead zone. While this option is on they are pinned to zero, so
        // the camera has no lag and no dead zone at all - the game uses the very same trick for its instant
        // camera moves (CameraManager and TrackSimpleTrigger zero m_XDamping / m_YDamping / m_ZDamping).
        private static readonly string[] LagFields =
        {
            "m_XDamping", "m_YDamping", "m_ZDamping",
            "m_HorizontalDamping", "m_VerticalDamping",
            "m_SoftZoneWidth", "m_SoftZoneHeight"
        };

        private static bool _enabled;
        private bool _memberAdded;    // this mod added the group member, so it is removed again on release
        private bool _weightApplied;  // this mod raised the member weight, so it is put back on release

        // Every damping / dead-zone value this mod zeroed on the active camera, with what it was.
        private readonly List<ZeroedField> _zeroedFields = new List<ZeroedField>();
        private object _zeroedCamera;

        // What the option is doing right now, for the monitor / toolbox readout.
        private static string _status = "not running";
        private bool _snapPending;   // set when the option is switched on: jump the camera onto the player

        // Cached Cinemachine plumbing (its types live in Cinemachine.dll, which is not referenced here).
        private Camera _brainCamera;
        private Component _brain;
        private static bool _groupApiReady;
        private static MethodInfo _findMember;
        private static MethodInfo _addMember;
        private static MethodInfo _removeMember;
        private static FieldInfo _targetsField;
        private static FieldInfo _weightField;
        private bool _errorLogged;

        /// <summary>One cinematic smoothing value this mod zeroed, plus what it was before.</summary>
        private sealed class ZeroedField
        {
            public Component Component;
            public FieldInfo Field;
            public float Original;
        }

        internal static bool Enabled { get { return _enabled; } }

        /// <summary>One line about what the option is doing, shown in the F1 monitor and the toolbox.</summary>
        internal static string Status { get { return _enabled ? _status : "off"; } }

        internal static void EnsureExists()
        {
            if (Instance != null) return;
            GameObject go = new GameObject("SlopMod_PlayerCameraFollow");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<PlayerCameraFollow>();
        }

        internal static void Toggle()
        {
            EnsureExists();
            Instance.ApplyEnabled(!_enabled);
        }

        /// <summary>Sets the option directly (used by the toolbox toggle).</summary>
        internal static void SetEnabled(bool enabled)
        {
            EnsureExists();
            Instance.ApplyEnabled(enabled);
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                UnityEngine.Object.Destroy(gameObject);
                return;
            }
            Instance = this;
            UnityEngine.Object.DontDestroyOnLoad(gameObject);
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            Release();
        }

        private void OnDisable()
        {
            Release();
        }

        private void ApplyEnabled(bool enabled)
        {
            if (_enabled == enabled) return;
            _enabled = enabled;

            if (enabled)
            {
                // Switching it on jumps the camera onto the player straight away.
                _snapPending = true;
                Info("Camera lock ON - the camera follows the player, including out-of-bounds falls.");
            }
            else
            {
                _snapPending = false;
                Release();
                Info("Camera lock OFF.");
            }
        }

        private void LateUpdate()
        {
            if (!_enabled) return;

            // Freecam drives the game cameras itself (it disables the Cinemachine brains), so leave the
            // whole rig alone while it is on; the frames after it is switched off resume following.
            if (FreeCam.Active)
            {
                _status = "paused (freecam owns the camera)";
                return;
            }

            GameplayManager gm = GameManager.m_gameplayManager;
            if (gm == null) { _status = "no gameplay"; return; }

            CameraManager cameraManager = gm.m_cameraManager;
            if (cameraManager == null) { _status = "no camera manager"; return; }

            Transform anchor = PlayerAnchor(gm);
            if (anchor == null) { _status = "no player"; return; }

            try
            {
                object group = GameReflection.GetField(cameraManager, "m_cinemachineTargetGroup");
                if (group != null) KeepPlayerInGroup(group, anchor);

                object active = ActiveVirtualCamera(cameraManager);
                if (active != null)
                {
                    FollowActiveCamera(active, anchor);
                    KillCameraLag(active);
                    _status = "on " + CameraName(active) + ", " + _zeroedFields.Count + " smoothing value(s) zeroed";

                    // Group membership, the follow target and the zeroed smoothing are all in place, so
                    // this is the moment the camera can be jumped onto the player without it gliding back.
                    if (_snapPending) SnapCameraNow(cameraManager, active);
                }
                else
                {
                    _status = "no virtual camera found";
                }
            }
            catch (Exception e)
            {
                _status = "error: " + e.GetType().Name;
                if (!_errorLogged)
                {
                    _errorLogged = true;
                    Warn("camera follow failed: " + e.GetType().Name + " " + e.Message);
                }
            }
        }

        /// <summary>
        /// Puts the player back into the camera target group when the game has dropped them (room change
        /// / lost-player recovery) and keeps their member weight dominant, so the camera frames them.
        /// </summary>
        private void KeepPlayerInGroup(object group, Transform anchor)
        {
            if (!ResolveGroupApi(group.GetType())) return;

            int index = (int)_findMember.Invoke(group, new object[] { anchor });
            if (index < 0)
            {
                _addMember.Invoke(group, new object[] { anchor, FocusWeight, MemberRadius });
                _memberAdded = true;
                return;
            }

            if (_targetsField == null || _weightField == null) return;

            Array members = (Array)_targetsField.GetValue(group);
            if (members == null || index >= members.Length) return;

            // CinemachineTargetGroup.Target is a struct, so the copy has to be written back.
            object member = members.GetValue(index);
            if (member == null) return;
            _weightField.SetValue(member, FocusWeight);
            members.SetValue(member, index);
            _weightApplied = true;
        }

        /// <summary>
        /// A virtual camera that follows a plain transform (the game's custom camera target, an activity
        /// target, ...) is pinned onto the player every frame, which also removes the vertical smoothing
        /// those targets apply themselves. A target that already hangs off the player follows them for
        /// free, and a target group is handled by <see cref="KeepPlayerInGroup"/>.
        /// </summary>
        private void FollowActiveCamera(object active, Transform anchor)
        {
            Transform followed = GetMemberValue(active, "Follow") as Transform;
            if (followed == null) return;
            if (followed == anchor || (_brainCamera != null && followed == _brainCamera.transform)) return;
            if (anchor.IsChildOf(followed) || followed.IsChildOf(anchor)) return;

            followed.position = anchor.position;
        }

        /// <summary>
        /// The Cinemachine brain on the main camera.
        ///
        /// The game's own <c>CameraManager.m_cameraCinemachineBrain</c> reference is used first: the brain
        /// type lives in Cinemachine.dll, in the <c>Cinemachine</c> namespace, so a lookup by simple name
        /// cannot find it (its full name is <c>Cinemachine.CinemachineBrain</c>). The assembly scan below
        /// is the same one <see cref="FreeCam"/> uses, comparing <c>Type.Name</c> instead.
        /// </summary>
        private Component ResolveBrain(CameraManager cameraManager)
        {
            Camera main = cameraManager.m_mainCamera;
            if (main == null) return null;
            if (_brain != null && _brainCamera == main) return _brain;

            _brainCamera = main;
            _brain = GameReflection.GetField(cameraManager, "m_cameraCinemachineBrain") as Component;
            if (_brain == null) _brain = FindBrainOn(main);
            return _brain;
        }

        /// <summary>Finds Cinemachine's brain component by type name across the loaded assemblies.</summary>
        private static Component FindBrainOn(Camera camera)
        {
            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                Type[] types;
                try { types = assemblies[i].GetTypes(); }
                catch { continue; }

                for (int j = 0; j < types.Length; j++)
                {
                    if (types[j].Name != "CinemachineBrain") continue;

                    Component brain = camera.GetComponent(types[j]);
                    if (brain != null) return brain;
                }
            }
            return null;
        }

        /// <summary>
        /// The virtual camera the brain is currently rendering through, falling back to the game's global
        /// gameplay camera (<c>MainCameraManager.m_globalVCAM</c>) when the brain has no active camera.
        /// </summary>
        private object ActiveVirtualCamera(CameraManager cameraManager)
        {
            Component brain = ResolveBrain(cameraManager);
            object active = brain == null ? null : GetMemberValue(brain, "ActiveVirtualCamera");
            if (active != null) return active;

            Component manager = MainCameraManagerOn(cameraManager);
            return manager == null ? null : GetMemberValue(manager, "m_globalVCAM");
        }

        /// <summary>The game's <c>MainCameraManager</c>, which sits on the main camera GameObject.</summary>
        private static Component MainCameraManagerOn(CameraManager cameraManager)
        {
            Camera main = cameraManager.m_mainCamera;
            if (main == null) return null;

            Type managerType = GameReflection.FindType("MainCameraManager");
            return managerType == null ? null : main.GetComponent(managerType);
        }

        /// <summary>
        /// Jumps the camera straight onto its target when the option is switched on. Cinemachine keeps a
        /// RAW (undamped) position and orientation alongside the smoothed ones it applies to the camera,
        /// so that raw state is written onto the camera and the camera's cached state is invalidated - the
        /// view then jumps instead of gliding across, and the stale state cannot blend it back.
        /// </summary>
        private void SnapCameraNow(CameraManager cameraManager, object active)
        {
            Camera camera = cameraManager.m_mainCamera;
            if (camera == null) return;

            object state = GetMemberValue(active, "State");
            object rawPosition = state == null ? null : GetMemberValue(state, "RawPosition");
            object rawOrientation = state == null ? null : GetMemberValue(state, "RawOrientation");

            if (rawPosition is Vector3) camera.transform.position = (Vector3)rawPosition;
            if (rawOrientation is Quaternion) camera.transform.rotation = (Quaternion)rawOrientation;

            SetMemberValue(active, "PreviousStateIsValid", false);

            // Ask the brain for an update now so the jump lands in this frame.
            Component brain = ResolveBrain(cameraManager);
            if (brain != null) GameReflection.InvokeQuiet(brain, "ManualUpdate");

            _snapPending = false;
        }

        /// <summary>Writes a field or property by name (property first, since the field may sit behind it).</summary>
        private static void SetMemberValue(object target, string name, object value)
        {
            if (target == null) return;

            Type type = target.GetType();
            PropertyInfo property = type.GetProperty(name);
            if (property != null && property.CanWrite)
            {
                property.SetValue(target, value, null);
                return;
            }

            FieldInfo field = type.GetField(name);
            if (field != null) field.SetValue(target, value);
        }

        /// <summary>Name of a virtual camera, for the status readout.</summary>
        private static string CameraName(object active)
        {
            Component component = active as Component;
            if (component != null) return component.name;

            object name = GetMemberValue(active, "Name");
            return name as string ?? "(unnamed)";
        }

        /// <summary>
        /// Removes every bit of camera smoothing on the active camera so it is pinned to the player with no
        /// lag at all: position damping, aim damping and the framing dead zone. The fields are collected
        /// once per active camera and re-asserted every frame, because the game saves and restores its own
        /// copies of them around instant camera moves.
        /// </summary>
        private void KillCameraLag(object active)
        {
            if (!ReferenceEquals(active, _zeroedCamera))
            {
                RestoreLagFields();
                _zeroedCamera = active;
                CollectLagFields(active);
            }

            for (int i = 0; i < _zeroedFields.Count; i++)
            {
                ZeroedField entry = _zeroedFields[i];
                if (entry.Component == null) continue;
                float current = (float)entry.Field.GetValue(entry.Component);
                if (current != 0f) entry.Field.SetValue(entry.Component, 0f);
            }
        }

        /// <summary>
        /// Finds every damping / dead-zone value on the virtual camera (its rig children included, for
        /// free-look cameras) and zeroes it, remembering the original so it can be put back.
        /// </summary>
        private void CollectLagFields(object active)
        {
            Component component = active as Component;
            if (component == null) return;

            Component[] components = component.gameObject.GetComponentsInChildren(typeof(Component), true) as Component[];
            if (components == null) return;

            for (int i = 0; i < components.Length; i++)
            {
                Component current = components[i];
                if (current == null) continue;

                FieldInfo[] fields = current.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                for (int j = 0; j < fields.Length; j++)
                {
                    FieldInfo field = fields[j];
                    if (field.FieldType != typeof(float) || !IsLagField(field.Name)) continue;

                    float value = (float)field.GetValue(current);
                    if (value == 0f) continue;

                    _zeroedFields.Add(new ZeroedField { Component = current, Field = field, Original = value });
                    field.SetValue(current, 0f);
                }
            }
        }

        private static bool IsLagField(string name)
        {
            for (int i = 0; i < LagFields.Length; i++)
            {
                if (string.Equals(LagFields[i], name, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        /// <summary>Puts the camera smoothing back the way the game had it.</summary>
        private void RestoreLagFields()
        {
            for (int i = 0; i < _zeroedFields.Count; i++)
            {
                ZeroedField entry = _zeroedFields[i];
                if (entry.Component != null && entry.Field != null) entry.Field.SetValue(entry.Component, entry.Original);
            }
            _zeroedFields.Clear();
            _zeroedCamera = null;
        }

        /// <summary>
        /// Undoes what this option changed: the member weight goes back to the game's first-player value,
        /// and a member this mod added is removed again (the game re-adds players by room on its own).
        /// </summary>
        private void Release()
        {
            RestoreLagFields();

            if (!_memberAdded && !_weightApplied) return;

            bool addedMember = _memberAdded;
            _memberAdded = false;
            _weightApplied = false;

            GameplayManager gm = GameManager.m_gameplayManager;
            if (gm == null || gm.m_cameraManager == null) return;

            try
            {
                object group = GameReflection.GetField(gm.m_cameraManager, "m_cinemachineTargetGroup");
                if (group == null || !ResolveGroupApi(group.GetType())) return;

                Transform anchor = PlayerAnchor(gm);
                if (anchor == null) return;

                int index = (int)_findMember.Invoke(group, new object[] { anchor });
                if (index < 0) return;

                if (_targetsField != null && _weightField != null)
                {
                    Array members = (Array)_targetsField.GetValue(group);
                    if (members != null && index < members.Length)
                    {
                        object member = members.GetValue(index);
                        if (member != null)
                        {
                            _weightField.SetValue(member, FirstPlayerWeight);
                            members.SetValue(member, index);
                        }
                    }
                }

                // The game tracks its own members in a private list; only take the member back out when
                // this mod is what put it in there.
                if (addedMember && !GameTracksMember(gm.m_cameraManager, anchor) && _removeMember != null)
                {
                    _removeMember.Invoke(group, new object[] { anchor });
                }
            }
            catch (Exception) { }
        }

        /// <summary>True when the game's own player list contains this transform.</summary>
        private static bool GameTracksMember(CameraManager cameraManager, Transform anchor)
        {
            object players = GameReflection.GetField(cameraManager, "_players");
            IList list = players as IList;
            if (list == null) return true; // cannot tell - be conservative and keep the member

            for (int i = 0; i < list.Count; i++)
            {
                if (ReferenceEquals(list[i], anchor)) return true;
            }
            return false;
        }

        /// <summary>The player's camera anchor: its own transform, which is what the game puts in the group.</summary>
        internal static Transform PlayerAnchor()
        {
            GameplayManager gm = GameManager.m_gameplayManager;
            return gm == null ? null : PlayerAnchor(gm);
        }

        /// <summary>The player's camera anchor: its own transform, which is what the game puts in the group.</summary>
        private static Transform PlayerAnchor(GameplayManager gm)
        {
            PlayerController player = GameReflection.FirstPlayerController();
            if (player == null && gm.m_playerControllers != null)
            {
                for (int i = 0; i < gm.m_playerControllers.Length; i++)
                {
                    if (gm.m_playerControllers[i] != null) { player = gm.m_playerControllers[i]; break; }
                }
            }
            if (player == null) return null;

            return player.m_cameraTransform != null ? player.m_cameraTransform : player.transform;
        }

        /// <summary>Resolves CinemachineTargetGroup's members API once (it never changes at runtime).</summary>
        private static bool ResolveGroupApi(Type groupType)
        {
            if (_groupApiReady) return _findMember != null && _addMember != null;
            _groupApiReady = true;

            _findMember = groupType.GetMethod("FindMember", new[] { typeof(Transform) });
            _addMember = groupType.GetMethod("AddMember", new[] { typeof(Transform), typeof(float), typeof(float) });
            _removeMember = groupType.GetMethod("RemoveMember", new[] { typeof(Transform) });
            _targetsField = groupType.GetField("m_Targets");

            if (_targetsField != null)
            {
                Type elementType = _targetsField.FieldType.GetElementType();
                if (elementType != null) _weightField = elementType.GetField("weight");
            }

            return _findMember != null && _addMember != null;
        }

        /// <summary>Property read that also works when the member is declared on an interface only.</summary>
        private static object GetMemberValue(object target, string name)
        {
            if (target == null) return null;

            Type type = target.GetType();
            PropertyInfo property = type.GetProperty(name);
            if (property != null) return property.GetValue(target, null);

            FieldInfo field = type.GetField(name);
            return field != null ? field.GetValue(target) : null;
        }

        private static void Info(string message)
        {
            if (SlopModPlugin.Log != null) SlopModPlugin.Log.LogInfo(message);
        }

        private static void Warn(string message)
        {
            if (SlopModPlugin.Log != null) SlopModPlugin.Log.LogWarning(message);
        }
    }
}
