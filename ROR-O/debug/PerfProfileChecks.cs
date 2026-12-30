#if DEBUG
// Dev-only. Switch the live BepInEx entries without saving the player's config.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Configuration;

namespace ROR_O
{
    internal static partial class SettingsProfiles
    {
        private static readonly List<Group> groups = new List<Group>();

        internal static void CheckProfiles(TextWriter writer)
        {
            if (groups.Count != 5)
            {
                throw new InvalidOperationException("Missing profile group");
            }

            foreach (Group group in groups)
            {
                var profile = group.ProfileEntry;
                ConfigFile config = profile.ConfigFile;
                var before = group.Options.Select(option => option.Entry.BoxedValue).ToArray();
                Profile previous = profile.Value;
                bool save = config.SaveOnConfigSet;
                config.SaveOnConfigSet = false;
                try
                {
                    foreach (Profile preset in new[] { Profile.Lossless, Profile.Performance, Profile.Potato })
                    {
                        profile.Value = Profile.Custom;
                        profile.Value = preset;
                        if (Detect(group) != preset || profile.Value != preset)
                        {
                            throw new InvalidOperationException($"Ambiguous preset {profile.Definition.Section} {preset}");
                        }

                        var entry = (ConfigEntry<bool>)group.Options.First(option => option.Entry.SettingType == typeof(bool)).Entry;
                        entry.Value = !entry.Value;
                        if (profile.Value != Profile.Custom)
                        {
                            throw new InvalidOperationException("Manual edit did not select Custom");
                        }

                        entry.Value = !entry.Value;
                        if (profile.Value != preset)
                        {
                            throw new InvalidOperationException("Restored preset not detected");
                        }
                    }

                    if (profile.Definition.Section == "Damage Numbers")
                    {
                        var soft = (ConfigEntry<int>)config["Damage Numbers", "Soft Particle Cap"];
                        var hard = (ConfigEntry<int>)config["Damage Numbers", "Hard Particle Cap"];
                        var last = (ConfigEntry<int>)config["Damage Numbers", "Absolute Particle Cap"];
                        soft.Value = 800;
                        if (soft.Value != 798 || hard.Value != 799 || last.Value != 800)
                        {
                            throw new InvalidOperationException("Raising the soft cap");
                        }

                        last.Value = 1;
                        if (soft.Value != 1 || hard.Value != 2 || last.Value != 3)
                        {
                            throw new InvalidOperationException("Lowering the absolute cap");
                        }
                    }
                }
                finally
                {
                    suppress++;
                    try
                    {
                        for (int i = 0; i < before.Length; i++)
                        {
                            group.Options[i].Entry.BoxedValue = before[i];
                        }

                        profile.Value = previous;
                    }
                    finally
                    {
                        suppress--;
                        config.SaveOnConfigSet = save;
                    }
                }

                if (profile.Value != previous || !before.SequenceEqual(group.Options.Select(o => o.Entry.BoxedValue)))
                {
                    throw new InvalidOperationException("Profile was not restored");
                }

                writer.WriteLine($"check profile {profile.Definition.Section} passed");
            }
        }
    }
}
#endif
