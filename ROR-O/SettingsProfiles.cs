using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using UnityEngine;

namespace ROR_O
{
    internal static partial class SettingsProfiles
    {
        internal enum Profile
        {
            Lossless,
            Performance,
            Potato,
            Custom
        }

        private static int suppress;
        private static Group? current;

        private sealed class Group
        {
            public Action<ConfigEntryBase?>? Normalize;
            public bool Adjusted;
            public ConfigEntry<Profile> ProfileEntry = null!;
            public readonly List<Option> Options = new List<Option>();
        }

        private sealed class Option
        {
            public ConfigEntryBase Entry = null!;
            public object Lossless = null!;
            public object Performance = null!;
            public object Potato = null!;
            public Action<EventHandler> Subscribe = null!;

            public object For(Profile profile)
            {
                switch (profile)
                {
                    case Profile.Lossless:
                        return Lossless;
                    case Profile.Performance:
                        return Performance;
                    case Profile.Potato:
                        return Potato;
                    default:
                        return Entry.BoxedValue;
                }
            }
        }

        // Consume old checkboxes in memory. The next normal config save writes their replacements.
        internal static bool TakeFlag(ConfigFile config, string section, string key, bool fallback = false)
        {
            bool save = config.SaveOnConfigSet;
            config.SaveOnConfigSet = false;
            try
            {
                ConfigEntry<bool> legacy = config.Bind(section, key, fallback, "Migrated setting");
                config.Remove(legacy.Definition);
                return legacy.Value;
            }
            finally
            {
                config.SaveOnConfigSet = save;
            }
        }

        public static ConfigEntry<Profile> Begin(ConfigFile config, string section, string? description = null)
        {
            if (current != null)
            {
                throw new InvalidOperationException("A settings profile group is already being built.");
            }

            current = new Group
            {
                ProfileEntry = config.Bind(
                    section,
                    "Profile",
                    Profile.Custom,
                    description ?? OptionCopy.Profile)
            };
            return current.ProfileEntry;
        }

        public static void Add(ConfigEntry<bool>? entry, bool lossless, bool performance, bool potato)
        {
            AddCore(entry, lossless, performance, potato);
        }

        public static void Add(ConfigEntry<int>? entry, int lossless, int performance, int potato)
        {
            AddCore(entry, lossless, performance, potato);
        }

        public static void Add(ConfigEntry<float>? entry, float lossless, float performance, float potato)
        {
            AddCore(entry, lossless, performance, potato);
        }

        // The edited value wins. Reflect any necessary changes to dependent sliders in
        // the config and the open menu, instead of silently clamping at the point of use.
        internal static void Ordered(int gap, params ConfigEntryBase[] entries)
        {
            if (current == null)
            {
                throw new InvalidOperationException("No settings profile group is being built.");
            }

            Group group = current;
            group.Normalize += edited =>
            {
                int index = edited == null ? 0 : Array.IndexOf(entries, edited);
                if (index < 0)
                {
                    return;
                }

                for (int i = index - 1; i >= 0; i--)
                {
                    group.Adjusted |= Limit(entries[i], Convert.ToDouble(entries[i + 1].BoxedValue) - gap, true);
                }

                for (int i = index + 1; i < entries.Length; i++)
                {
                    group.Adjusted |= Limit(entries[i], Convert.ToDouble(entries[i - 1].BoxedValue) + gap, false);
                }
            };
        }

        private static bool Limit(ConfigEntryBase entry, double limit, bool upper)
        {
            double value = Convert.ToDouble(entry.BoxedValue);
            if (upper ? value > limit : value < limit)
            {
                Assign(entry, Convert.ChangeType(limit, entry.SettingType));
                return true;
            }

            return false;
        }

        internal static ConfigDescription Range<T>(string description, T min, T max) where T : IComparable
        {
            return new ConfigDescription(description, new AcceptableValueRange<T>(min, max));
        }

        public static void End()
        {
            Group group = current ?? throw new InvalidOperationException("No settings profile group is being built.");
            current = null;
#if DEBUG
            // Dev-only. Inspect the same groups used by the actual controls.
            groups.Add(group);
#endif
            if (group.ProfileEntry.Value == Profile.Custom)
            {
                group.Normalize?.Invoke(null);
                AssignProfile(group, Detect(group));
            }
            else
            {
                Apply(group, group.ProfileEntry.Value);
            }

            group.ProfileEntry.SettingChanged += (_, __) =>
            {
                if (suppress > 0 || group.ProfileEntry.Value == Profile.Custom)
                {
                    return;
                }

                Apply(group, group.ProfileEntry.Value);
            };

            foreach (Option option in group.Options)
            {
                Option captured = option;
                captured.Subscribe((_, __) =>
                {
                    if (suppress > 0)
                    {
                        return;
                    }

                    suppress++;
                    try
                    {
                        group.Adjusted = false;
                        group.Normalize?.Invoke(captured.Entry);
                    }
                    finally
                    {
                        suppress--;
                    }

                    Profile detected = Detect(group);
                    if (group.ProfileEntry.Value != detected)
                    {
                        AssignProfile(group, detected);
                    }
                    else if (group.Adjusted)
                    {
                        RefreshOpenControls();
                    }
                });
            }
        }

        private static void AddCore<T>(ConfigEntry<T>? entry, object lossless, object performance, object potato)
        {
            if (entry == null || current == null)
            {
                return;
            }

            current.Options.Add(new Option
            {
                Entry = entry,
                Lossless = lossless,
                Performance = performance,
                Potato = potato,
                Subscribe = handler => entry.SettingChanged += handler
            });
        }

        private static void Apply(Group group, Profile profile)
        {
            suppress++;
            try
            {
                foreach (Option option in group.Options)
                {
                    Assign(option.Entry, option.For(profile));
                }
            }
            finally
            {
                suppress--;
            }

            RefreshOpenControls();
        }

        private static void AssignProfile(Group group, Profile profile)
        {
            if (group.ProfileEntry.Value == profile)
            {
                return;
            }

            suppress++;
            try
            {
                group.ProfileEntry.Value = profile;
            }
            finally
            {
                suppress--;
            }

            RefreshOpenControls();
        }

        private static Type? modSettingType;
        private static readonly Dictionary<Type, MethodInfo?> UpdateControlsByType = new Dictionary<Type, MethodInfo?>();

        // Risk of Options copies a setting into its slider only when the row is enabled. A preset changes the values
        // while the row stays open, so the controls keep showing the previous values until the category is rebuilt.
        private static void RefreshOpenControls()
        {
            if (modSettingType == null)
            {
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (assembly.GetName().Name != "RiskOfOptions")
                    {
                        continue;
                    }

                    modSettingType = assembly.GetType("RiskOfOptions.Components.Options.ModSetting");
                    break;
                }
            }

            if (modSettingType == null)
            {
                return;
            }

            UnityEngine.Object[] controls = UnityEngine.Object.FindObjectsOfType(modSettingType);
            foreach (UnityEngine.Object control in controls)
            {
                Type type = control.GetType();
                if (!UpdateControlsByType.TryGetValue(type, out MethodInfo? updateControls))
                {
                    updateControls = FindUpdateControls(type);
                    UpdateControlsByType.Add(type, updateControls);
                }

                updateControls?.Invoke(control, null);
            }
        }

        private static MethodInfo? FindUpdateControls(Type type)
        {
            while (type != null)
            {
                MethodInfo? method = type.GetMethod(
                    "UpdateControls",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (method != null)
                {
                    return method;
                }

                type = type.BaseType;
            }

            return null;
        }

        private static void Assign(ConfigEntryBase entry, object value)
        {
            if (ValuesEqual(entry.BoxedValue, value))
            {
                return;
            }

            entry.BoxedValue = value;
        }

        private static Profile Detect(Group group)
        {
            if (Matches(group, Profile.Lossless))
            {
                return Profile.Lossless;
            }

            if (Matches(group, Profile.Performance))
            {
                return Profile.Performance;
            }

            if (Matches(group, Profile.Potato))
            {
                return Profile.Potato;
            }

            return Profile.Custom;
        }

        private static bool Matches(Group group, Profile profile)
        {
            foreach (Option option in group.Options)
            {
                if (!ValuesEqual(option.Entry.BoxedValue, option.For(profile)))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool ValuesEqual(object? current, object expected)
        {
            if (current is float currentFloat && expected is float expectedFloat)
            {
                return Math.Abs(currentFloat - expectedFloat) <= 0.0001f;
            }

            return Equals(current, expected);
        }
    }
}
