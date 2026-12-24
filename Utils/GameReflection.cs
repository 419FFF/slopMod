using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace SlopMod
{
    /// <summary>
    /// Small reflection toolkit so slopMod can talk to game code whose members change between game
    /// versions.
    ///
    /// slopMod is compiled against the 0.20.3.2 assembly, but it has to keep working on 1.0.10(65)C where
    /// some methods were removed or changed signature (e.g. <c>StickerManager.OpenMenu</c> went from
    /// <c>(int,bool,bool)</c> to <c>(PlayerController)</c>) and where <c>MainMenu.Start</c> no longer
    /// exists. Anything that is not guaranteed identical across versions is resolved through here at
    /// runtime (by name + argument count) instead of being bound at compile time, so one DLL keeps
    /// working on both. Every lookup is cached.
    /// </summary>
    internal static class GameReflection
    {
        private const BindingFlags AnyMember =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
            BindingFlags.Static | BindingFlags.FlattenHierarchy;

        private static readonly Dictionary<string, Type> TypeCache = new Dictionary<string, Type>();

        /// <summary>Assembly-CSharp (the assembly that defines <see cref="GameManager"/>).</summary>
        internal static Assembly GameAssembly
        {
            get { return typeof(GameManager).Assembly; }
        }

        /// <summary>Finds a game type by simple name (game types live in the global namespace).</summary>
        internal static Type FindType(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;

            Type cached;
            if (TypeCache.TryGetValue(name, out cached)) return cached;

            Type t = GameAssembly.GetType(name, false);
            if (t == null)
            {
                Assembly[] asms = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < asms.Length && t == null; i++)
                {
                    try { t = asms[i].GetType(name, false); }
                    catch { }
                }
            }

            TypeCache[name] = t;
            return t;
        }

        internal static MethodInfo FindMethod(Type type, string name, int argCount, bool isStatic)
        {
            if (type == null) return null;

            MethodInfo[] methods = type.GetMethods(AnyMember);
            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo m = methods[i];
                if (m.Name != name) continue;
                if (m.IsStatic != isStatic) continue;
                if (m.GetParameters().Length != argCount) continue;
                return m;
            }
            return null;
        }

        internal static bool HasMethod(Type type, string name, int argCount, bool isStatic)
        {
            return FindMethod(type, name, argCount, isStatic) != null;
        }

        /// <summary>
        /// Finds the most derived declaration of a method. <see cref="Type.GetMethods(BindingFlags)"/> also
        /// returns inherited members and in no particular order, so an override - a menu's
        /// <c>SubmitButtonPerformed</c>, say - can lose to the empty stub on its base class, which looks
        /// exactly like "the call silently does nothing".
        /// </summary>
        internal static MethodInfo FindMostDerivedMethod(Type type, string name, int argCount)
        {
            const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic |
                                          BindingFlags.Instance | BindingFlags.Static |
                                          BindingFlags.DeclaredOnly;

            for (Type t = type; t != null; t = t.BaseType)
            {
                MethodInfo[] methods = t.GetMethods(Declared);
                for (int i = 0; i < methods.Length; i++)
                {
                    MethodInfo m = methods[i];
                    if (m.Name != name) continue;
                    if (m.GetParameters().Length != argCount) continue;
                    return m;
                }
            }
            return null;
        }

        internal static bool HasMostDerived(object target, string name, int argCount)
        {
            return target != null && FindMostDerivedMethod(target.GetType(), name, argCount) != null;
        }

        /// <summary>Invokes the most derived <paramref name="name"/>. True when it was found and ran.</summary>
        internal static bool InvokeMostDerived(object target, string name, params object[] args)
        {
            if (target == null) return false;

            int argc = args != null ? args.Length : 0;
            MethodInfo m = FindMostDerivedMethod(target.GetType(), name, argc);
            if (m == null) return false;

            try
            {
                m.Invoke(target, args);
                return true;
            }
            catch (Exception e)
            {
                Exception inner = (e is TargetInvocationException) ? e.InnerException : e;
                Warn(target.GetType().Name + "." + name + " failed: " +
                     (inner != null ? inner.GetType().Name + " " + inner.Message : e.Message));
                return false;
            }
        }

        // --- fields / properties ---

        internal static FieldInfo FindField(Type type, string name)
        {
            if (type == null) return null;
            return type.GetField(name, AnyMember);
        }

        internal static object GetField(object target, string name)
        {
            if (target == null) return null;
            Type asType = target as Type;
            FieldInfo f = FindField(asType ?? target.GetType(), name);
            if (f == null) return null;
            return f.GetValue(asType != null ? null : target);
        }

        internal static bool SetField(object target, string name, object value)
        {
            if (target == null) return false;
            Type asType = target as Type;
            FieldInfo f = FindField(asType ?? target.GetType(), name);
            if (f == null) return false;
            f.SetValue(asType != null ? null : target, value);
            return true;
        }

        internal static object GetStaticField(Type type, string name)
        {
            return GetField(type, name);
        }

        internal static object GetProperty(object target, string name)
        {
            if (target == null) return null;
            Type asType = target as Type;
            PropertyInfo p = (asType ?? target.GetType()).GetProperty(name, AnyMember);
            if (p == null || !p.CanRead) return null;
            return p.GetValue(asType != null ? null : target, null);
        }

        /// <summary>Convenience for <c>GameManager.m_x</c> style static fields.</summary>
        internal static object GameStatic(string typeName, string fieldName)
        {
            return GetField(FindType(typeName), fieldName);
        }

        // --- invocation ---

        /// <summary>
        /// Invokes <paramref name="name"/> on <paramref name="target"/>. Pass a <see cref="Type"/> as the
        /// target to call a static method. Returns null (with a log) when the member is missing or throws,
        /// so a version mismatch degrades instead of breaking the plugin.
        /// </summary>
        internal static object Invoke(object target, string name, params object[] args)
        {
            if (target == null) return null;

            Type asType = target as Type;
            Type type = asType ?? target.GetType();
            bool isStatic = asType != null;
            int argc = args != null ? args.Length : 0;

            MethodInfo m = FindMethod(type, name, argc, isStatic);
            if (m == null)
            {
                Warn(type.Name + "." + name + "(" + argc + " args) not found.");
                return null;
            }

            try
            {
                return m.Invoke(isStatic ? null : target, args);
            }
            catch (Exception e)
            {
                Exception inner = (e is TargetInvocationException) ? e.InnerException : e;
                Warn(type.Name + "." + name + " failed: " +
                     (inner != null ? inner.GetType().Name + " " + inner.Message : e.Message));
                return null;
            }
        }

        /// <summary>Invokes a method and coerces the result to bool (false when missing/failed).</summary>
        internal static bool InvokeBool(object target, string name, params object[] args)
        {
            object r = Invoke(target, name, args);
            return r is bool && (bool)r;
        }

        /// <summary>True if a method with this name + argument count exists (instance or static).</summary>
        internal static bool Has(object target, string name, int argCount)
        {
            if (target == null) return false;
            Type asType = target as Type;
            Type type = asType ?? target.GetType();
            return FindMethod(type, name, argCount, asType != null) != null;
        }

        /// <summary>Invoke without logging a warning (used for probing optional members).</summary>
        internal static object InvokeQuiet(object target, string name, params object[] args)
        {
            if (target == null) return null;

            Type asType = target as Type;
            Type type = asType ?? target.GetType();
            bool isStatic = asType != null;
            int argc = args != null ? args.Length : 0;

            MethodInfo m = FindMethod(type, name, argc, isStatic);
            if (m == null) return null;

            try { return m.Invoke(isStatic ? null : target, args); }
            catch { return null; }
        }

        /// <summary>
        /// The first player controller. <c>GameplayManager.GetFirstPlayerControllerByInputID</c> gained an
        /// optional parameter on 1.0.10(65)C (<c>(bool fallbackToLatestNonAIPlayer = false)</c>), so the
        /// 0-arg call the mod was compiled against no longer binds there - call it with either arity.
        /// </summary>
        internal static PlayerController FirstPlayerController()
        {
            object gm = GameManager.m_gameplayManager;
            if (gm == null) return null;

            object player = InvokeQuiet(gm, "GetFirstPlayerControllerByInputID");
            if (player == null) player = InvokeQuiet(gm, "GetFirstPlayerControllerByInputID", false);
            return player as PlayerController;
        }

        /// <summary>
        /// Teleports a player. <c>PlayerMovementKinematic.TeleportTo</c> takes 2 parameters up to 1.0.6,
        /// 5 on 1.10A/B and 6 on 1.0.10, so everything after the position gets the game's own default.
        /// </summary>
        internal static void TeleportTo(object playerMovement, Vector3 position)
        {
            if (playerMovement == null) return;

            MethodInfo method = FindMostDerivedMethod(playerMovement.GetType(), "TeleportTo", 2) ??
                                FindMostDerivedMethod(playerMovement.GetType(), "TeleportTo", 5) ??
                                FindMostDerivedMethod(playerMovement.GetType(), "TeleportTo", 6);
            if (method == null)
            {
                Warn("TeleportTo not found on this game version.");
                return;
            }

            ParameterInfo[] parameters = method.GetParameters();
            object[] args = new object[parameters.Length];
            args[0] = position;
            for (int i = 1; i < args.Length; i++) args[i] = parameters[i].DefaultValue;
            method.Invoke(playerMovement, args);
        }

        private static MethodInfo _changeGameState;

        private static MethodInfo ChangeGameStateMethod
        {
            get
            {
                if (_changeGameState == null)
                {
                    _changeGameState = FindMostDerivedMethod(typeof(GameStateManager), "ChangeGameState", 1) ??
                                       FindMostDerivedMethod(typeof(GameStateManager), "ChangeGameState", 2);
                }
                return _changeGameState;
            }
        }

        /// <summary>
        /// True on 1.0.5 and newer, where <c>ChangeGameState</c> gained an <c>isInstant</c> argument. On
        /// those builds the sticker book menu, not the sticker, also owns the state changes around an
        /// unlock reveal.
        /// </summary>
        internal static bool StateChangeHasInstantOption
        {
            get { return ChangeGameStateMethod != null && ChangeGameStateMethod.GetParameters().Length > 1; }
        }

        /// <summary>
        /// <c>GameStateManager.ChangeGameState</c>. A direct call compiled against 1.0 throws
        /// MissingMethodException on 1.0.5 and newer, so extra arguments are filled with their defaults.
        /// </summary>
        internal static void ChangeGameState(StatesClass.GameState state)
        {
            GameStateManager states = GameManager.m_gameStateManager;
            MethodInfo method = ChangeGameStateMethod;
            if (states == null || method == null) return;

            ParameterInfo[] parameters = method.GetParameters();
            object[] args = new object[parameters.Length];
            args[0] = state;
            for (int i = 1; i < args.Length; i++) args[i] = parameters[i].DefaultValue;
            method.Invoke(states, args);
        }

        private static void Warn(string message)
        {
            if (SlopModPlugin.Log != null) SlopModPlugin.Log.LogWarning("GameReflection: " + message);
            else Debug.LogWarning("[SlopMod] GameReflection: " + message);
        }
    }
}
