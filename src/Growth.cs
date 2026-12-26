using System;
using System.Collections.Generic;
using System.Reflection;
using HBS;
using Necro;
using Necro.Data.Stats;
using Necro.Signaling;
using UnityEngine;

namespace StaffModCore
{
    // Улучшение у статуи поднимает не только здоровье (в игре это защита), но и запас сил.
    // К четырём улучшениям игры добавлены ещё два: они дают только запас сил.
    public static class StaminaGrowth
    {
        public const float PerLevel = 10f; // за первые четыре улучшения 100 -> 140
        public const float PerExtraLevel = 15f; // за пятое и шестое 140 -> 170
        const int ExtraLevels = 2;
        const int ExtraPriceStep = 1500; // 3500 за четвёртое, затем 5000 и 6500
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

            basePrice = upgrade.baseValue;
            gameCap = Actor.RestorationCap;
            gameMultiplier = Actor.RestorationMultiplier;
            Actor.RestorationCap = gameCap + ExtraLevels;
            isReady = true;
            Debug.Log("[StaffMod] stamina growth +" + PerLevel + "/+" + PerExtraLevel + ", upgrades " + Actor.RestorationCap);
        }

        static bool isReady;
        static int basePrice, gameCap;
        static float gameMultiplier;
        static int pricedLevel = -1;

        // Сколько добавочных улучшений уже поправлено: здоровье снято, запас сил доведён до +15. Предмет-улучшение
        // создаётся заново вместе с характеристиками героя, поэтому счёт ведётся по нему.
        static readonly Dictionary<Item, int> corrected = new Dictionary<Item, int>();

        // Вызывать в LateUpdate: покупка идёт в сопрограмме, и поправка ложится в том же кадре.
        public static void Update()
        {
            if (!isReady) return;
            if (LazySingletonBehavior<ActorManager>.HasInstance)
                foreach (Actor actor in LazySingletonBehavior<ActorManager>.Instance.Actors)
                    if (actor != null && actor.IsPlayer) CorrectExtraLevels(actor);

            if (!ThirdPersonCameraControl.HasInstance) return;
            Actor hero = ThirdPersonCameraControl.Instance.CharacterActor;
            Inventory inventory = ThirdPersonCameraControl.Instance.Inventory;
            if (hero == null || inventory == null) return;
            int level = Level(inventory.GetUpgrade(Upgrade));
            if (level == pricedLevel) return;
            pricedLevel = level;
            Actor.RestorationMultiplier = Multiplier(level + 1);
            RxRestorationPoint.OnCurrencyChange();
        }

        static int Level(Item upgrade) { return upgrade == null ? 0 : upgrade.intValue; }

        static void CorrectExtraLevels(Actor actor)
        {
            Inventory inventory = Inventory.Get(actor.gameObject, true);
            Item upgrade = inventory == null ? null : inventory.GetUpgrade(Upgrade);
            if (upgrade == null) return;
            int extra = Mathf.Max(0, upgrade.intValue - gameCap), done;
            corrected.TryGetValue(upgrade, out done);
            if (extra == done) return;
            corrected[upgrade] = extra;
            actor.AddMods(new[]
            {
                new StatModPair(Stats.DefendBonus, done - extra),
                new StatModPair(Stats.StaminaMax, (extra - done) * (PerExtraLevel - PerLevel))
            });
        }

        public static int Price(int level)
        {
            int last = Mathf.CeilToInt(basePrice + gameMultiplier * (Mathf.Min(level, gameCap) - 1) * basePrice);
            return last + Mathf.Max(0, level - gameCap) * ExtraPriceStep;
        }

        // Игра считает цену так: base + множитель * (уровень - 1) * base, с округлением вверх.
        static float Multiplier(int level)
        {
            if (level <= gameCap) return gameMultiplier;
            return (Price(level) - basePrice - 0.5f) / ((level - 1) * basePrice);
        }

        static float LimitExhaustion(StatCollection stats, StatDef def, float value)
        {
            float max = stats.GetValue(Stats.StaminaMax);
            return Mathf.Clamp(value, 0f, max - Mathf.Min(AlwaysLeft, max * 0.25f));
        }
    }
}
