using System;
using System.Collections.Generic;
using HBS;
using Necro;
using UnityEngine;

namespace StaffModCore
{
    // Вызывается загрузчиком (Loader.cs) после проверки подписи.
    public static class Entry
    {
        public static void Start(GameObject host) { host.AddComponent<StaffPowers>(); }
    }

    public class Power
    {
        public string Title;
        public string[] Effects;
        public float Cooldown;
        public bool NeedsTarget;
        public bool IsBeam;
        public bool Instant; // без анимации, сразу по нажатию
        public Power(string title, float cooldown, bool needsTarget, bool isBeam, params string[] effects)
        {
            Title = title; Cooldown = cooldown; NeedsTarget = needsTarget; IsBeam = isBeam; Effects = effects;
        }
    }

    public class StaffPowers : MonoBehaviour
    {
        const KeyCode Key = KeyCode.T;
        const string MoveSetName = "ms-weapon-staff";
        const string WandMoveSet = "ms-weapon-wand";
        const ActionDef.IntentType CastIntent = ActionDef.IntentType.I1H; // заряженный удар посохом о землю

        static readonly Dictionary<string, Power> Powers = new Dictionary<string, Power>
        {
            { "StaffOfUnpronouncable", new Power("Взрыв", 5f, false, false, "ShellMage10", "FX_AoE10", "Blast10") },
            { "StaffOfInscruitable", new Power("Телепорт", 5f, true, false, "TeleportClose") { Instant = true } },
            { "StaffOfBewilderment", new Power("Луч", 5f, false, true, "Shoot_ShellMageBeam") },
            { "StaffOfWTF", new Power("Призыв", 30f, false, false, "SummonShellmageMinions") { Instant = true } },
        };

        readonly Dictionary<string, ActionDef> casts = new Dictionary<string, ActionDef>();
        bool isChecked;
        string message;
        float messageUntil;
        float beamWatchUntil;
        WeaponBody beamWeapon;
        float pressedUntil;
        float nextGestureCheck;
        WeaponBody gestureWeapon;
        ActorBody gestureBody;

        void Update()
        {
            try { Tick(); }
            catch (Exception e) { Debug.LogError("[StaffMod] " + e); }
        }

        void Tick()
        {
            if (!isChecked)
            {
                DataManager data = LazySingletonBehavior<DataManager>.Instance;
                if (data == null || !data.IsReady) return;
                isChecked = true;
                SelfCheck();
            }
            if (Time.time < beamWatchUntil) HoldBeam();
            UpdateBeamGesture();
            if (Input.GetKeyDown(Key)) pressedUntil = Time.time + 0.5f;
            if (Time.time < pressedUntil) TryCast();
            if (Input.GetKeyDown(TestKey)) DropStaffs();
        }

        // Роняет все четыре посоха под ноги герою.
        const KeyCode TestKey = KeyCode.F8;

        void DropStaffs()
        {
            if (!ThirdPersonCameraControl.HasInstance) return;
            Actor actor = ThirdPersonCameraControl.Instance.CharacterActor;
            if (actor == null || !actor.IsAlive) return;
            DataManager data = LazySingletonBehavior<DataManager>.Instance;
            foreach (string id in Powers.Keys)
                ItemDrop.DeferItemDrop(actor.Position, actor.transform.rotation,
                    data.Items.Get(id).CreateItem(), (ItemDrop.ItemDropType)3, false, true, null);
            Say("Посохи под ногами");
            Debug.Log("[StaffMod] test staffs dropped");
        }

        void TryCast()
        {
            if (!ThirdPersonCameraControl.HasInstance) return;
            NecroKeyboardManager keys = SceneSingletonBehavior<NecroKeyboardManager>.Instance;
            if (keys == null || keys.CurMouseState != NecroKeyboardManager.MouseState.IN_GAME) return;

            ThirdPersonCameraControl cam = ThirdPersonCameraControl.Instance;
            Actor actor = cam.CharacterActor;
            if (actor == null || !actor.IsAlive || actor.ActorDef == null) return;

            WeaponBody weapon = Inventory.Get(actor.gameObject, true).GetActiveEquippedFromBone("j_r_weapon", true) as WeaponBody;
            if (weapon == null || weapon.ItemDef == null) return;
            string staff = weapon.ItemDef.id;
            Power power;
            if (!Powers.TryGetValue(staff, out power)) return;

            if (actor.IsUsingItem || actor.IsInteracting || actor.IsJumping || actor.IsFalling) return;

            if (actor.IsAnimLock) return; // подождём конца текущего движения
            pressedUntil = 0f;

            ActionDef cast = GetCast(actor.ActorDef.group, staff, power);
            if (cast == null) { Say(power.Title + ": персонаж не поддерживается"); return; }

            if (!weapon.CooldownReady(cast))
            {
                Say(power.Title + ": перезарядка");
                return;
            }
            // Сначала проверка без траты выносливости.
            if (!actor.TryAttack(weapon, cast, true))
            {
                if (actor.Stamina < Actor.StaminaToActivateAction * actor.GetAttackStaminaModifier(cast)) Say(power.Title + ": не хватает выносливости");
                return;
            }
            if (power.NeedsTarget && actor.TargetActor == null)
            {
                TargetableObject t = cam.FindBestTargetableObject();
                if (t == null || t.actor == null || !t.actor.IsAlive || !actor.IsHostile(t.actor))
                {
                    Say(power.Title + ": нет цели");
                    return;
                }
                cam.FocusObject = t;
            }
            if (!actor.TryAttack(weapon, cast, false)) return;

            if (power.Instant)
            {
                weapon.IncrementCooldown(cast);
                if (power.NeedsTarget) TeleportTo(actor, actor.TargetActor);
                else GameEffectManager.ApplyEffects(cast.triggerEffects, actor, weapon, cast, null, actor.Position);
                Debug.Log("[StaffMod] instant " + staff + " by " + actor.ActorDef.id);
                return;
            }

            actor.PlayAction(cast);
            cam.ApplyAimAssist(actor.transform.forward, weapon);
            if (power.IsBeam)
            {
                beamWeapon = weapon;
                beamWatchUntil = Time.time + 4f;
            }
            Debug.Log("[StaffMod] cast " + staff + " by " + actor.ActorDef.id);
        }

        // Те же расстояния, что у игрового TeleportClose, но без его задержки 0,25 с.
        void TeleportTo(Actor actor, Actor target)
        {
            Vector3 before = actor.Position;
            float touch = actor.Radius + target.Radius;
            actor.CombatTeleport(target.Position, touch + 0.5f, touch + 1f, 0f);
            if ((actor.Position - before).sqrMagnitude < 0.01f)
            {
                Say("Телепорт: рядом с целью нет места");
                return;
            }
            // Только эффект появления: парный ApplyTeleportSource прячет модель героя.
            actor.ApplyTeleportDestination();
        }

        // Жест выстрела из жезла подключается, пока в руке посох луча.
        // В наборе жезла только клипы стрельбы, удары посоха не меняются.
        void UpdateBeamGesture()
        {
            if (Time.time < nextGestureCheck) return;
            nextGestureCheck = Time.time + 0.2f;
            if (!ThirdPersonCameraControl.HasInstance) return;
            Actor actor = ThirdPersonCameraControl.Instance.CharacterActor;
            if (actor == null || !actor.IsAlive || actor.ActorDef == null || actor.Body == null) return;

            Inventory inv = Inventory.Get(actor.gameObject, true);
            WeaponBody right = inv.GetActiveEquippedFromBone("j_r_weapon", true) as WeaponBody;
            RangedWeapon left = inv.GetActiveEquippedFromBone("j_l_weapon", true) as RangedWeapon;
            Power power;
            bool need = left == null && right != null && right.ItemDef != null && HasWandGesture(actor.ActorDef.group)
                && Powers.TryGetValue(right.ItemDef.id, out power) && power.IsBeam;

            if (need && (gestureWeapon != right || gestureBody != actor.Body))
            {
                gestureWeapon = right;
                gestureBody = actor.Body;
                actor.SetAnimOverridesFromMoveSet(WandMoveSet, false, null);
                Debug.Log("[StaffMod] wand gesture on");
            }
            else if (!need && gestureWeapon != null)
            {
                gestureWeapon = null;
                gestureBody = null;
                // Вернуть арбалету или жезлу в левой руке его собственные клипы.
                if (left != null && left.ItemDef != null)
                    actor.SetAnimOverridesFromMoveSet(left.ItemDef.moveSet, false, null);
            }
        }

        // У Arcanist в игре нет набора жезла, ему остаётся удар посохом.
        static bool HasWandGesture(string group) { return group == "Thief" || group == "Brute"; }

        // Луч гаснет, когда посох перестаёт "бить", а у героя это доли секунды.
        // Отвязываем его от взмаха: он живёт до конца анимации атаки.
        void HoldBeam()
        {
            if (beamWeapon == null) { beamWatchUntil = 0f; return; }
            foreach (Laser laser in FindObjectsOfType<Laser>())
            {
                if (laser.sourceWeapon != beamWeapon) continue;
                beamWeapon.RemoveStrikeListener(laser);
                beamWeapon.SetStriking(false, 0); // сам посох во время выстрела не бьёт
                beamWatchUntil = 0f;
                Debug.Log("[StaffMod] beam started");
                return;
            }
        }

        ActionDef GetCast(string group, string staff, Power power)
        {
            string key = group + "/" + staff;
            ActionDef cast;
            if (casts.TryGetValue(key, out cast)) return cast;

            DataManager data = LazySingletonBehavior<DataManager>.Instance;
            ActionDef source = FindAction(data, group, MoveSetName, CastIntent);
            if (source != null)
            {
                List<EffectDef> effects = new List<EffectDef>();
                foreach (string id in power.Effects)
                {
                    EffectDef e;
                    if (data.Effects.TryGet(id, out e) && e != null) effects.Add(e);
                    else Debug.LogError("[StaffMod] effect not found: " + id);
                }
                cast = Copy(source);
                cast.triggerEffects = effects.ToArray();
                cast.cooldown = power.Cooldown;
                ActionDef wand = power.IsBeam && HasWandGesture(group)
                    ? FindAction(data, group, WandMoveSet, ActionDef.IntentType.I3) : null;
                if (wand != null)
                {
                    // Урон и расход сил остаются от удара, движение берётся от жезла.
                    cast.id = wand.id;
                    cast.intentType = wand.intentType;
                    cast.animControlCode = wand.animControlCode;
                    cast.preconditionLabels = wand.preconditionLabels;
                    cast.stateLabel = wand.stateLabel;
                    cast.ribbonAlpha = wand.ribbonAlpha;
                }
            }
            casts[key] = cast;
            return cast;
        }

        static ActionDef FindAction(DataManager data, string group, string moveSet, ActionDef.IntentType intent)
        {
            foreach (string id in data.ActionDefs.Keys)
            {
                ActionDef a = data.ActionDefs.Get(id);
                if (a != null && a.group == group && a.intentType == intent && !a.inAir && a.ContainsMoveSet(moveSet)) return a;
            }
            return null;
        }

        // id остаётся прежним: по нему другие игроки увидят обычную анимацию удара.
        static ActionDef Copy(ActionDef s)
        {
            ActionDef d = new ActionDef();
            foreach (System.Reflection.FieldInfo f in typeof(ActionDef).GetFields(
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                f.SetValue(d, f.GetValue(s));
            return d;
        }

        void SelfCheck()
        {
            foreach (string group in new string[] { "Thief", "Brute", "Arcanist" })
                foreach (KeyValuePair<string, Power> p in Powers)
                {
                    ActionDef c = GetCast(group, p.Key, p.Value);
                    Debug.Log("[StaffMod] check " + group + "/" + p.Key + ": " + (c == null ? "NO ACTION"
                        : c.id + " anim=" + c.animControlCode.animTrigger + "/" + c.animControlCode.animIndex + " effects=" + c.triggerEffects.Length + "/" + p.Value.Effects.Length));
                }
        }

        void Say(string text)
        {
            message = text;
            messageUntil = Time.realtimeSinceStartup + 1.5f;
        }

        void OnGUI()
        {
            if (message == null || Time.realtimeSinceStartup > messageUntil) return;
            GUIStyle style = new GUIStyle(GUI.skin.label);
            style.alignment = TextAnchor.MiddleCenter;
            style.fontSize = Mathf.Max(16, Screen.height / 45);
            Rect r = new Rect(0, Screen.height * 0.78f, Screen.width, style.fontSize * 2f);
            style.normal.textColor = Color.black;
            GUI.Label(new Rect(r.x + 2, r.y + 2, r.width, r.height), message, style);
            style.normal.textColor = Color.white;
            GUI.Label(r, message, style);
        }
    }
}
