using System;
using System.Collections.Generic;

namespace RavenfieldMemory
{
    static class ClassCreatorPoolChecks
    {
        sealed class Variant { public string skinName; }
        sealed class Loadout
        {
            public string primary = "old", secondary = "side", tool1 = "", tool2 = "smoke", tool3 = null;
            public string[] primaryPoolNames = { "rifle", "rifle [pack]", "rifle" };
            public string[] secondaryPoolNames = null, tool1PoolNames = { "grenade" };
            public string[] tool2PoolNames = new string[0], tool3PoolNames = { "kit", " ", null };
        }
        sealed class Row
        {
            public Variant[] skins = { new Variant { skinName = "one" }, new Variant { skinName = "two" } };
            public Variant[] driverSkins = { new Variant { skinName = "driver" }, null };
            public Variant[] gunnerSkins = { new Variant { skinName = "gunner" } };
            public Variant[] pilotSkins = { new Variant { skinName = "pilot" } };
            public Loadout loadout = new Loadout();
        }
        sealed class Team { public Row[] classes = { null, new Row(), new Row() }; }
        sealed class Config { public Team eagle = new Team(), raven = new Team(); }

        static void Main()
        {
            var pools = new ClassCreatorPools(typeof(Config));
            var config = new Config();
            config.raven.classes[1].skins[0].skinName = "raven";
            var skins = new List<string>();
            var weapons = new List<string>();
            Action<int, string> add = (t, name) => weapons.Add(t + name);
            pools.Visit(config, skins.Add, add);
            if (skins.Count != 6 || !new HashSet<string>(skins).SetEquals(new[] {
                "one", "two", "driver", "gunner", "pilot", "raven" })) throw new Exception("skin coverage");
            if (weapons.Count != 12) throw new Exception("pool deduplication");
            foreach (var name in new[] { "rifle", "rifle [pack]", "side", "grenade", "smoke", "kit" })
                if (!weapons.Contains("0" + name) || !weapons.Contains("1" + name)) throw new Exception(name);
            config.eagle = null;
            config.raven.classes = null;
            pools.Visit(null, skins.Add, add);
            pools.Visit(config, skins.Add, add);
            if (skins.Count != 6 || weapons.Count != 12) throw new Exception("empty configuration");
            Console.WriteLine("PASS Class Creator both teams, role pools, variants, five equipment slots and missing rows");
        }
    }
}
