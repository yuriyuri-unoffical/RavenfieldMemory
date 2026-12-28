using System;
using System.Collections.Generic;
using System.Reflection;

namespace RavenfieldMemory
{
    // RCC keeps its pools separately from TeamInfo. Resolve names through RCC
    // so its canonicalization, qualified names and bot rules still apply.
    internal sealed class ClassCreatorPools
    {
        readonly FieldInfo[] teams, skins, singles, pools;
        readonly FieldInfo classes, skinName, loadout;

        internal ClassCreatorPools(Type config)
        {
            teams = Fields(config, "eagle", "raven");
            classes = Field(teams[0].FieldType, "classes");
            var definition = classes.FieldType.GetElementType();
            skins = Fields(definition, "skins", "driverSkins", "gunnerSkins", "pilotSkins");
            skinName = Field(skins[0].FieldType.GetElementType(), "skinName");
            loadout = Field(definition, "loadout");
            singles = Fields(loadout.FieldType, "primary", "secondary", "tool1", "tool2", "tool3");
            pools = Array.ConvertAll(singles, f => Field(loadout.FieldType, f.Name + "PoolNames"));
            if (teams[0].FieldType != teams[1].FieldType || skinName.FieldType != typeof(string) ||
                Array.Exists(skins, f => f.FieldType != skins[0].FieldType) ||
                Array.Exists(singles, f => f.FieldType != typeof(string)) ||
                Array.Exists(pools, f => f.FieldType != typeof(string[])))
                throw new MissingMemberException("Class Creator pool types changed");
        }

        static FieldInfo Field(Type type, string name)
        {
            var field = type == null ? null : type.GetField(name, BindingFlags.Public | BindingFlags.Instance);
            if (field == null) throw new MissingFieldException("Class Creator " + name);
            return field;
        }

        static FieldInfo[] Fields(Type type, params string[] names)
        {
            return Array.ConvertAll(names, name => Field(type, name));
        }

        internal void Visit(object config, Action<string> skin, Action<int, string> weapon)
        {
            if (config == null) return;
            var skinNames = new HashSet<string>();
            for (int t = 0; t < teams.Length; ++t)
            {
                var team = teams[t].GetValue(config);
                var rows = team == null ? null : (Array)classes.GetValue(team);
                if (rows == null) continue;
                var weapons = new HashSet<string>();
                foreach (var row in rows)
                {
                    if (row == null) continue;
                    foreach (var field in skins)
                    {
                        var variants = (Array)field.GetValue(row);
                        if (variants == null) continue;
                        foreach (var variant in variants)
                        {
                            if (variant == null) continue;
                            var name = (string)skinName.GetValue(variant);
                            if (!string.IsNullOrWhiteSpace(name) && skinNames.Add(name)) skin(name);
                        }
                    }
                    var slots = loadout.GetValue(row);
                    if (slots == null) continue;
                    for (int i = 0; i < pools.Length; ++i)
                    {
                        var names = (string[])pools[i].GetValue(slots);
                        if (names == null || names.Length == 0) names = new[] { (string)singles[i].GetValue(slots) };
                        foreach (var name in names)
                            if (!string.IsNullOrWhiteSpace(name) && weapons.Add(name)) weapon(t, name);
                    }
                }
            }
        }
    }
}
