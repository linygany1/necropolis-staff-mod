using System;
using System.Collections.Generic;
using System.Reflection;
using HBS;
using InControl;
using Necro;
using Necro.UI;
using UnityEngine;
using UnityEngine.UI;

namespace StaffModCore
{
    // Запас болтов: 40 на героя, из них 10 в арбалете. Общий для всех арбалетов, хранится в сохранении игры.
    public static class Crossbow
    {
        const int Max = 40;
        const int Magazine = 10;
        const int BoltPrice = 10;
        const string Currency = "Gem1";
        const string MoveSetName = "ms-weapon-crossbow";
        const string Bone = "j_l_weapon";
        const float ReloadFrom = 0.42f; // тяжёлый выстрел: отсюда начинается перезарядка
        const float ReloadDone = 0.8f;  // болты уже в арбалете
        const InputControlType BuyKey = InputControlType.Action3;

        // В сохранении нет места для «ноль болтов», поэтому хранится число на единицу больше.
        // Нет записи: герой новый или из старого сохранения, запас полный.
        const string TotalKey = "StaffMod_Bolts";
        const string LoadedKey = "StaffMod_BoltsLoaded";

        static readonly HashSet<string> Shops = new HashSet<string> { "DevarNormal", "OldManNormal", "Chemist" };

        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly FieldInfo Triggered = typeof(WeaponBody).GetField("hasTriggeredGameEffect", Private);
        static readonly FieldInfo StoreData = typeof(ItemMenuController).GetField("storeData", Private);
        static readonly FieldInfo CurShop = typeof(StoreMenuData).GetField("curShop", Private);
        static readonly FieldInfo ActiveButtons = typeof(ItemMenuLayout).GetField("activeButtons", Private);
        static readonly FieldInfo ItemName = typeof(PlayerWidget).GetField("activeItemText", Private);

        public static Action<string> Say = delegate { };

        class Shot
        {
            public ActionDef Def;
            public float Stamina;
            public float Exhaustion;
            public bool Heavy;
        }

        static readonly List<Shot> shots = new List<Shot>();
        static bool armed = true;      // следующий выстрел настоящий
        static bool wasFired;
        static bool wantReload;
        static bool toldEmpty;
        static bool buyPressed;
        static WeaponBody current;

        public static void Apply(DataManager data)
        {
            foreach (string id in data.ActionDefs.Keys)
            {
                ActionDef a = data.ActionDefs.Get(id);
                if (a == null || !a.ContainsMoveSet(MoveSetName)) continue;
                if (a.group != "Thief" && a.group != "Brute" && a.group != "Arcanist") continue; // только герои
                shots.Add(new Shot { Def = a, Stamina = a.staminaCostAdj, Exhaustion = a.exhaustion,
                    Heavy = a.intentType == ActionDef.IntentType.I4 });
            }
            Debug.Log("[StaffMod] crossbow ammo " + Magazine + "/" + Max + ", shots " + shots.Count);
        }

        public static int Total(Inventory inv) { return Read(inv, TotalKey, Max); }
        public static int Loaded(Inventory inv) { return Mathf.Min(Read(inv, LoadedKey, Magazine), Total(inv)); }

        static int Read(Inventory inv, string key, int full)
        {
            int n = inv.GetAmmo(key);
            return n == 0 ? full : Mathf.Clamp(n - 1, 0, full);
        }

        static void Write(Inventory inv, int total, int loaded)
        {
            inv.SetAmmo(TotalKey, total + 1);
            inv.SetAmmo(LoadedKey, loaded + 1);
        }

        // Вызывается и в Update, и в LateUpdate: выстрел происходит между ними.
        public static void Update()
        {
            if (shots.Count == 0) return;
            Actor actor = null;
            Inventory inv = null;
            WeaponBody weapon = null;
            if (ThirdPersonCameraControl.HasInstance)
            {
                actor = ThirdPersonCameraControl.Instance.CharacterActor;
                inv = ThirdPersonCameraControl.Instance.Inventory;
            }
            if (actor != null && inv != null)
            {
                weapon = inv.GetActiveEquippedFromBone(Bone, true) as WeaponBody;
                if (weapon != null && (weapon.ItemDef == null || weapon.ItemDef.moveSet != MoveSetName)) weapon = null;
            }
            UpdateCounter(weapon == null || !actor.IsAlive ? null : inv);
            UpdateShop(inv);
            if (weapon == null) { current = null; wantReload = false; return; }

            bool fired = (bool)Triggered.GetValue(weapon);
            if (weapon != current) { current = weapon; wasFired = fired; wantReload = false; }
            if (fired && !wasFired && armed)
            {
                int left = Mathf.Max(0, Total(inv) - 1);
                int loaded = Mathf.Max(0, Loaded(inv) - 1);
                Write(inv, left, loaded);
                if (loaded == 0 && left > 0) wantReload = true;
            }
            wasFired = fired;
            SetArmed(Loaded(inv) > 0);
            Shot shot = actor.IsAlive && actor.IsAttacking ? Find(actor.CurrentAction) : null;
            if (shot != null) Attacking(actor, inv, shot, fired);
            else if (wantReload && CanReload(actor)) Reload(actor, inv);
        }

        static Shot Find(ActionDef def)
        {
            if (def != null)
                foreach (Shot s in shots)
                    if (s.Def == def) return s;
            return null;
        }

        // Пустой арбалет: анимация та же, но болт не вылетает и силы не тратятся.
        static void SetArmed(bool value)
        {
            armed = value;
            foreach (Shot s in shots)
            {
                s.Def.ignoreWeaponTriggerEffects = !value;
                s.Def.staminaCostAdj = value ? s.Stamina : -1f;
                s.Def.exhaustion = value ? s.Exhaustion : 0f;
            }
        }

        static void Attacking(Actor actor, Inventory inv, Shot shot, bool fired)
        {
            int total = Total(inv);
            if (total == 0)
            {
                if (!fired) toldEmpty = false;
                else if (!toldEmpty) { toldEmpty = true; Say("Болты кончились: купи у Девара, Старика или Химика"); }
                return;
            }
            if (!shot.Heavy) { if (!armed) wantReload = true; return; }
            if (actor.thisAnimator.IsInTransition(0) || !actor.thisAnimator.GetCurrentClipName(0).Contains("crossbow")) return;
            float t = actor.thisAnimator.GetCurrentStateNormalizedTime(0);
            if (!armed && !fired && t < ReloadFrom)
            {
                Animator a = actor.thisAnimator.GameObject.GetComponent<Animator>();
                if (a != null) a.Play(actor.thisAnimator.GetCurrentState(0), 0, ReloadFrom);
            }
            else if (t >= ReloadDone && t < 1f)
            {
                wantReload = false;
                int loaded = Mathf.Min(Magazine, total);
                if (Loaded(inv) != loaded) Write(inv, total, loaded);
            }
        }

        static bool CanReload(Actor actor)
        {
            return actor.IsAlive && actor.IsMovingOrIdle && !actor.IsAnimLock && !actor.IsInteracting && !actor.IsUsingItem && !MenuOpen;
        }

        static void Reload(Actor actor, Inventory inv)
        {
            wantReload = false; // прервали перезарядку: начнётся снова при следующей попытке выстрелить
            if (Total(inv) == 0 || Loaded(inv) > 0) return;
            ActionDef heavy = actor.GetActionFromIntent(ActionDef.IntentType.I4);
            if (Find(heavy) != null) actor.PlayAction(heavy);
        }

        static bool MenuOpen
        {
            get { return SceneSingletonBehavior<ItemMenuController>.HasInstance && ItemMenuController.IsShowing; }
        }

        // Число болтов под названием предмета быстрого доступа.
        static Text label;
        static string labelText;

        static void UpdateCounter(Inventory inv)
        {
            if (inv == null || !MainHUD.HasInstance || MainHUD.Instance.playerWidget == null)
            {
                if (label != null) label.gameObject.SetActive(false);
                labelText = null;
                return;
            }
            if (label == null)
            {
                Text source = ItemName.GetValue(MainHUD.Instance.playerWidget) as Text;
                if (source == null) return;
                label = UnityEngine.Object.Instantiate(source);
                label.name = "StaffMod bolts";
                label.transform.SetParent(source.transform.parent, false);
                foreach (LocalizedText l in label.GetComponentsInChildren<LocalizedText>(true)) UnityEngine.Object.Destroy(l);
                label.horizontalOverflow = HorizontalWrapMode.Overflow;
                label.verticalOverflow = VerticalWrapMode.Overflow;
                label.supportRichText = true;
                label.alignment = TextAnchor.UpperLeft;
                label.color = Color.white; // у образца цвет меняется: название гаснет через пару секунд
                label.rectTransform.anchoredPosition = source.rectTransform.anchoredPosition + Vector2.down * source.fontSize * 1.3f;
                labelText = null;
            }
            int loaded = Loaded(inv);
            string text = "Болты " + (loaded == 0 ? "<color=#FF5040>0</color>" : loaded.ToString()) + " / " + (Total(inv) - loaded);
            if (text == labelText) return;
            labelText = text;
            label.text = text;
            label.gameObject.SetActive(true);
        }

        // Кнопка в лавке: одним нажатием до полного запаса, а если гемов мало, то на сколько хватит.
        static string buttonText;
        static int pressFrame = -1;

        static void UpdateShop(Inventory inv)
        {
            if (inv == null || !MenuOpen || ItemMenuController.Instance.CurrentMenu != ItemMenuController.InGameMenus.STORE)
            {
                buyPressed = false; buttonText = null;
                return;
            }
            Shop shop = CurShop.GetValue(StoreData.GetValue(ItemMenuController.Instance)) as Shop;
            if (shop == null || shop.Def == null || !Shops.Contains(shop.Def.id)) return;
            int need = Max - Total(inv);
            int count = need;
            while (count > 0 && inv.GetAdjustedStoreCost(Currency, count * BoltPrice) > inv.GetCurrency(Currency)) count--;
            int price = count > 0 ? inv.GetAdjustedStoreCost(Currency, count * BoltPrice) : 0;

            InputDevice device = LazySingletonBehavior<UIManager>.Instance.ActiveDevice;
            if (buyPressed || (device != null && device.GetControl(BuyKey).WasPressed && pressFrame != Time.frameCount))
            {
                buyPressed = false;
                pressFrame = Time.frameCount;
                if (count > 0)
                {
                    inv.RemoveCurrency(Currency, price);
                    int total = Total(inv) + count;
                    Write(inv, total, Mathf.Min(Magazine, total));
                    Debug.Log("[StaffMod] bolts bought " + count + " for " + price);
                    AudioBankManager.Instance.audioUISelect.PostEvent();
                    ItemMenuController.Instance.RefreshActiveMenu();
                }
                else AudioBankManager.Instance.audioUIDeny.PostEvent();
                buttonText = null;
                return;
            }

            string text = need == 0 ? "Болты полные (" + Max + ")"
                : count == 0 ? "Болты: нужно " + inv.GetAdjustedStoreCost(Currency, BoltPrice) + " гемов"
                : "Болты +" + count + " за " + price + " гемов";
            ItemMenuLayout layout = ItemMenuController.Instance.SharedLayout;
            var buttons = (Dictionary<InputControlType, ButtonTextLayout>)ActiveButtons.GetValue(layout);
            if (text == buttonText && buttons.ContainsKey(BuyKey)) return;
            buttonText = text;
            layout.AddButton(BuyKey, text, delegate { buyPressed = true; },
                count > 0 ? ButtonTextLayout.ButtonState.ACTIVE : ButtonTextLayout.ButtonState.INACTIVE);
        }
    }
}
