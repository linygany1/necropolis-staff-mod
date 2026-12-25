using System;
using System.Reflection;
using HBS;
using Necro;
using Necro.Data.Stats;
using UnityEngine;

namespace StaffModCore
{
    // Улучшение у статуи поднимает не только защиту, но и запас сил.
    public static class StaminaGrowth
    {
        public const float PerLevel = 10f; // уровней у статуи четыре: 100 -> 140
        const string Upgrade = "Restoration_Upgrade";

        // Усталость от заряженных ударов съедает запас, но 25 единиц игра оставляет всегда,
        // а для заряженного удара нужно 25,01. В игре это "четверть запаса": при большем запасе
        // остаток перевалил бы за порог и заряженные удары стали бы бесконечными.
        const float AlwaysLeft = 25f;

        // Прибавка висит на самом улучшении, поэтому игра сама накладывает её при покупке и загрузке.
        // В сохранение она не попадает: без мода запас снова станет обычным.
        public static void Apply(DataManager data)
        {
            FieldInfo mapper = typeof(StatDef).GetField("mapper", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            ItemDef upgrade = data.Items.Get(Upgrade);
            if (mapper == null || upgrade == null) { Debug.LogError("[StaffMod] stamina growth: not supported"); return; }
            mapper.SetValue(Stats.Exhaustion, new StatDef.ValueMapper(LimitExhaustion));
            if (upgrade.passiveMods == null) upgrade.passiveMods = new StatCollection();
            upgrade.passiveMods.SetValue(Stats.StaminaMax, PerLevel);
            Debug.Log("[StaffMod] stamina growth +" + PerLevel);
        }

        static float LimitExhaustion(StatCollection stats, StatDef def, float value)
        {
            float max = stats.GetValue(Stats.StaminaMax);
            return Mathf.Clamp(value, 0f, max - Mathf.Min(AlwaysLeft, max * 0.25f));
        }
    }
}
