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
        public bool OwnGesture; // жест из Gesture.cs вместо выстрела
        public bool Knockdown; // луч почти не ранит, но валит с ног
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
            // синий, красный, золотой, призрачный
            { "StaffOfUnpronouncable", new Power("Сбивающий луч", 15f, false, true, "Shoot_ShellMageBeam") { Knockdown = true } },
            { "StaffOfBewilderment", new Power("Луч", 60f, false, true, "Shoot_ShellMageBeam") },
            { "StaffOfInscruitable", new Power("Телепорт", 90f, true, false) },
            { "StaffOfWTF", new Power("Призыв", 300f, false, false, "SummonShellmageMinions") { OwnGesture = true } },
        };

        readonly Dictionary<string, ActionDef> casts = new Dictionary<string, ActionDef>();
        bool isChecked;
        string message;
        float messageUntil;
        float beamWatchUntil;
        WeaponBody beamWeapon;
        string beamStaff;
        readonly Cooldowns cooldowns = new Cooldowns();
        readonly StaffGlow glow = new StaffGlow();
        readonly BeamTint tint = new BeamTint();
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
            UpdatePending();
            UpdateSlam();
            CheckGesture();
            tint.Update();
            UpdateGlow();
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

        // Кристалл посоха гаснет после применения, понемногу разгорается и вспыхивает, когда способность готова.
        void UpdateGlow()
        {
            WeaponBody weapon = null;
            Power power = null;
            if (ThirdPersonCameraControl.HasInstance)
            {
                Actor actor = ThirdPersonCameraControl.Instance.CharacterActor;
                if (actor != null && !actor.IsAlive) cooldowns.Clear(); // новый герой начинает с готовыми посохами
                if (actor != null && actor.IsAlive)
                    weapon = Inventory.Get(actor.gameObject, true).GetActiveEquippedFromBone("j_r_weapon", true) as WeaponBody;
                if (weapon != null && (weapon.ItemDef == null || !Powers.TryGetValue(weapon.ItemDef.id, out power))) weapon = null;
            }
            glow.Hold(weapon);
            if (weapon != null) glow.Set(slam.Active ? slam.Glow : cooldowns.Glow(weapon.ItemDef.id, power.Cooldown));
        }

        void TryCast()
        {
            if (!ThirdPersonCameraControl.HasInstance) return;
            NecroKeyboardManager keys = SceneSingletonBehavior<NecroKeyboardManager>.Instance;
            if (keys == null || keys.CurMouseState != NecroKeyboardManager.MouseState.IN_GAME) return;

            ThirdPersonCameraControl cam = ThirdPersonCameraControl.Instance;
            CastWith(cam.CharacterActor, cam);
        }

        public void CastWith(Actor actor, ThirdPersonCameraControl cam)
        {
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

            float left = cooldowns.Left(staff);
            if (left > 0f)
            {
                cooldowns.Blink();
                int sec = Mathf.CeilToInt(left);
                Say(power.Title + ": перезарядка " + (sec / 60) + ":" + (sec % 60).ToString("00"));
                return;
            }
            // Сначала проверка без траты выносливости.
            if (!actor.TryAttack(weapon, cast, true))
            {
                if (actor.Stamina < Actor.StaminaToActivateAction * actor.GetAttackStaminaModifier(cast)) Say(power.Title + ": не хватает выносливости");
                return;
            }
            if (power.NeedsTarget && actor.TargetActor == null && cam != null)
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

            weapon.SetStriking(false, 0); // сбрасывает отметку о прошлом срабатывании
            if (power.OwnGesture && slam.Begin(actor, weapon))
            {
                slamCast = cast; slamWeapon = weapon; slamActor = actor;
                Debug.Log("[StaffMod] gesture " + staff + " by " + actor.ActorDef.id);
                return;
            }
            actor.PlayAction(cast);
            if (cam != null) cam.ApplyAimAssist(actor.transform.forward, weapon);
            if (power.IsBeam)
            {
                beamWeapon = weapon;
                beamStaff = staff;
                beamWatchUntil = Time.time + 4f;
            }
            else pending = new Pending { Actor = actor, Weapon = weapon, Staff = staff, Power = power, Target = actor.TargetActor, Started = Time.time };
            Debug.Log("[StaffMod] cast " + staff + " by " + actor.ActorDef.id);
        }

        // Способность, которая ждёт своего момента в анимации.
        class Pending
        {
            public Actor Actor, Target;
            public WeaponBody Weapon;
            public string Staff;
            public Power Power;
            public float Started;
            public bool Triggered;
        }

        static readonly System.Reflection.FieldInfo HasTriggered = typeof(WeaponBody).GetField("hasTriggeredGameEffect",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
        const float TeleportDelay = 0.35f; // чтобы жест успел быть виден до прыжка
        Pending pending;
        readonly RaiseAndSlam slam = new RaiseAndSlam();
        ActionDef slamCast;
        WeaponBody slamWeapon;
        Actor slamActor;

        void LateUpdate()
        {
            try { slam.Pose(); }
            catch (Exception e) { Debug.LogError("[StaffMod] gesture: " + e); }
        }

        void UpdateSlam()
        {
            if (!slam.Update()) return;
            GameEffectManager.ApplyEffects(slamCast.triggerEffects, slamActor, slamWeapon, slamCast, null, slamActor.Position);
            CameraShakeEmitter.DoShake(slamActor.Position, 0.6f);
            string staff = slamWeapon.ItemDef.id;
            cooldowns.Start(staff, Powers[staff].Cooldown);
            Debug.Log("[StaffMod] done: " + staff);
        }

        void UpdatePending()
        {
            Pending p = pending;
            if (p == null) return;
            float t = Time.time - p.Started;
            if (p.Actor == null || !p.Actor.IsAlive || p.Weapon == null || p.Actor.IsStagger || p.Actor.IsKnockdown || t > 5f
                || (!p.Triggered && t > 0.5f && !p.Actor.IsAttacking))
            {
                // Движение сбили: способность не сработала, перезарядка не тратится.
                if (p.Triggered || (p.Weapon != null && (bool)HasTriggered.GetValue(p.Weapon))) Finish(p);
                else { pending = null; Debug.Log("[StaffMod] interrupted: " + p.Staff); }
                return;
            }
            if (!p.Triggered && (bool)HasTriggered.GetValue(p.Weapon)) p.Triggered = true;
            if (p.Triggered && (!p.Power.NeedsTarget || t >= TeleportDelay)) Finish(p);
        }

        void Finish(Pending p)
        {
            pending = null;
            if (p.Weapon != null) p.Weapon.SetStriking(false, 0); // сам посох при этом не бьёт
            if (p.Power.NeedsTarget)
            {
                if (p.Actor == null || !p.Actor.IsAlive || p.Actor.IsStagger || p.Actor.IsKnockdown) return;
                if (p.Target == null || !p.Target.IsAlive) { Say(p.Power.Title + ": нет цели"); return; }
                if (!TeleportTo(p.Actor, p.Target)) return; // не прыгнули, перезарядку не тратим
            }
            cooldowns.Start(p.Staff, p.Power.Cooldown);
            Debug.Log("[StaffMod] done: " + p.Staff);
        }

        // Те же расстояния, что у игрового TeleportClose, но без его задержки 0,25 с.
        bool TeleportTo(Actor actor, Actor target)
        {
            Vector3 before = actor.Position;
            float touch = actor.Radius + target.Radius;
            actor.CombatTeleport(target.Position, touch + 0.5f, touch + 1f, 0f);
            if ((actor.Position - before).sqrMagnitude < 0.01f)
            {
                Say("Телепорт: рядом с целью нет места");
                return false;
            }
            // Только эффект появления: парный ApplyTeleportSource прячет модель героя.
            actor.ApplyTeleportDestination();
            return true;
        }

        // Жест выстрела из жезла подключается, пока в руке посох со способностью.
        // В наборе жезла только клипы стрельбы, удары посоха не меняются.
        void CheckGesture()
        {
            if (Time.time < nextGestureCheck) return;
            nextGestureCheck = Time.time + 0.2f;
            if (ThirdPersonCameraControl.HasInstance) UpdateGesture(ThirdPersonCameraControl.Instance.CharacterActor);
        }

        public void UpdateGesture(Actor actor)
        {
            if (actor == null || !actor.IsAlive || actor.ActorDef == null || actor.Body == null) return;

            Inventory inv = Inventory.Get(actor.gameObject, true);
            WeaponBody right = inv.GetActiveEquippedFromBone("j_r_weapon", true) as WeaponBody;
            RangedWeapon left = inv.GetActiveEquippedFromBone("j_l_weapon", true) as RangedWeapon;
            Power power;
            bool need = left == null && right != null && right.ItemDef != null && HasWandGesture(actor.ActorDef.group)
                && Powers.TryGetValue(right.ItemDef.id, out power);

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
                // Перезарядка идёт с выстрела: сорванный замах её не тратит.
                cooldowns.Start(beamStaff, Powers[beamStaff].Cooldown);
                if (Powers[beamStaff].Knockdown) tint.Apply(laser);
                Debug.Log("[StaffMod] beam started: " + beamStaff);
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
                cast.cooldown = 0f; // перезарядку считает мод: игровая сбрасывается при смене оружия
                if (power.Knockdown)
                {
                    cast.ignoreWeaponStrikeEffects = true;
                    cast.heftMod = -20; // обычный толчок убран: падение решает только KnockdownHit
                    cast.strikeEffects = new EffectDef[] { KnockdownHit.Create(data) };
                }
                ActionDef wand = HasWandGesture(group)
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
        public static T Copy<T>(T s) where T : new()
        {
            T d = new T();
            foreach (System.Reflection.FieldInfo f in typeof(T).GetFields(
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

    // Общие для всех посохов одного вида: смена оружия перезарядку не обнуляет.
    public class Cooldowns
    {
        const float FlashTime = 0.8f;
        readonly Dictionary<string, float> readyAt = new Dictionary<string, float>();

        public void Start(string staff, float seconds) { readyAt[staff] = Time.time + seconds; }
        public void Clear() { readyAt.Clear(); blinkAt = -10f; }

        // Нажали, а посох ещё разряжен: кристалл тускло мигнёт.
        const float BlinkRise = 0.1f, BlinkFall = 0.4f;
        float blinkAt = -10f;

        public void Blink() { if (Time.time - blinkAt > BlinkRise + BlinkFall) blinkAt = Time.time; }

        float BlinkPhase()
        {
            float t = Time.time - blinkAt;
            float k = t < BlinkRise ? t / BlinkRise : 1f - (t - BlinkRise) / BlinkFall;
            return Mathf.Clamp01(k);
        }

        public float Left(string staff)
        {
            float t;
            return readyAt.TryGetValue(staff, out t) ? Mathf.Max(0f, t - Time.time) : 0f;
        }

        // 0 сразу после применения, до 0,45 к концу перезарядки, вспышка до 3 и ровная 1, когда готово.
        public float Glow(string staff, float total)
        {
            float t;
            if (!readyAt.TryGetValue(staff, out t)) return 1f;
            float left = t - Time.time;
            if (left > 0f)
            {
                float charge = 0.45f * (1f - left / total);
                return Mathf.Lerp(charge, 0.4f + 0.6f * charge, BlinkPhase()); // вспышка всегда тусклее готового посоха
            }
            return 1f + 2f * Mathf.Clamp01(1f + left / FlashTime);
        }
    }

    public class StaffGlow
    {
        // У золотого посоха своего свечения нет, даём ему тёплое.
        static readonly Color Fallback = new Color(2.2f, 1.3f, 0.25f, 3f);
        static readonly System.Reflection.FieldInfo LightIntensity = typeof(NecroLight).GetField("m_Intensity",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);

        static readonly System.Reflection.FieldInfo FxGroup = typeof(WeaponBody).GetField("fxGroup",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);

        readonly MaterialPropertyBlock block = new MaterialPropertyBlock();
        readonly List<Renderer> renderers = new List<Renderer>();
        readonly List<Color> colors = new List<Color>();
        readonly List<NecroLight> lights = new List<NecroLight>();
        readonly List<float> intensities = new List<float>();
        // У призрачного посоха кроме кристалла светятся ореол и дымка.
        readonly List<ParticleSystem> haze = new List<ParticleSystem>();
        bool ghost;
        bool hazeOn;
        WeaponBody held;

        public void Hold(WeaponBody weapon)
        {
            if (held == weapon && (weapon != null || (object)held == null)) return;
            Set(1f); // отпущенный посох снова светит как обычно
            haze.Clear(); ghost = false; hazeOn = true;
            renderers.Clear(); colors.Clear(); lights.Clear(); intensities.Clear();
            held = weapon;
            if (weapon == null) return;
            foreach (MeshRenderer r in weapon.GetComponentsInChildren<MeshRenderer>(true))
            {
                Material m = r.sharedMaterial;
                if (m == null || !m.HasProperty("_EmissionColor") || !m.HasProperty("_PrimaryColor")) continue;
                if (r.sharedMaterials.Length > 1) ghost = true;
                Color c = m.GetColor("_EmissionColor");
                renderers.Add(r);
                colors.Add(c.maxColorComponent > 0.01f ? c : Fallback);
            }
            if (ghost)
            {
                foreach (ParticleSystem p in weapon.GetComponentsInChildren<ParticleSystem>(true))
                    if (!p.name.StartsWith("shuriken")) haze.Add(p); // shuriken_* это эффекты замаха
            }
            if (LightIntensity == null) return;
            foreach (NecroLight l in weapon.GetComponentsInChildren<NecroLight>(true))
            {
                lights.Add(l);
                intensities.Add((float)LightIntensity.GetValue(l));
            }
        }

        public void Set(float k)
        {
            for (int i = 0; i < renderers.Count; i++)
            {
                if (renderers[i] == null) continue;
                renderers[i].GetPropertyBlock(block);
                block.SetColor("_EmissionColor", colors[i] * k);
                if (ghost)
                {
                    // Его кристалл яркий сам по себе, поэтому приглушаем и цвет.
                    float c = Mathf.Lerp(0.12f, 1f, k);
                    block.SetColor("_Color", new Color(c, c, c, 1f));
                }
                renderers[i].SetPropertyBlock(block);
            }
            if (ghost && hazeOn != k >= 1f)
            {
                hazeOn = k >= 1f;
                foreach (ParticleSystem p in haze)
                {
                    if (p == null) continue;
                    ParticleSystem.EmissionModule e = p.emission;
                    e.enabled = hazeOn;
                }
                if (held != null && FxGroup != null)
                {
                    Necro.FX.WeaponFXGroup fx = FxGroup.GetValue(held) as Necro.FX.WeaponFXGroup;
                    if (fx != null) fx.Activate(hazeOn);
                }
            }
            for (int i = 0; i < lights.Count; i++)
            {
                if (lights[i] == null) continue;
                LightIntensity.SetValue(lights[i], intensities[i] * k);
                lights[i].UpdateShaderParams();
            }
        }
    }

    // Луч берётся из общего запаса с лучами магов, поэтому после выстрела возвращаем ему красный цвет.
    public class BeamTint
    {
        static readonly Color Blue = new Color(0.1f, 0.6f, 1f, 1f);
        readonly Dictionary<LineRenderer, Material> originals = new Dictionary<LineRenderer, Material>();
        readonly Dictionary<Material, Material> blues = new Dictionary<Material, Material>();
        Laser laser;

        public void Apply(Laser target)
        {
            Restore();
            laser = target;
            foreach (LineRenderer line in target.GetComponentsInChildren<LineRenderer>(true))
            {
                Material red = line.sharedMaterial;
                if (red == null) continue;
                Material blue;
                if (!blues.TryGetValue(red, out blue) || blue == null)
                {
                    blue = new Material(red);
                    blue.SetColor("_Color", Blue);
                    blues[red] = blue;
                }
                originals[line] = red;
                line.sharedMaterial = blue;
            }
        }

        public void Update()
        {
            if (originals.Count > 0 && (laser == null || !laser.gameObject.activeInHierarchy)) Restore();
        }

        void Restore()
        {
            foreach (KeyValuePair<LineRenderer, Material> p in originals)
                if (p.Key != null) p.Key.sharedMaterial = p.Value;
            originals.Clear();
            laser = null;
        }
    }

    // Попадание синего луча: слабый урон и падение.
    public static class KnockdownHit
    {
        const float Damage = 0.15f; // доля от урона красного луча
        static readonly System.Reflection.MethodInfo Knockdown = typeof(Actor).GetMethod("NotifyWeaponKnockdown",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);

        // id обычного HitDamage сохранён: его знают игры других участников.
        public static EffectDef Create(DataManager data)
        {
            EffectDef e = StaffPowers.Copy(data.Effects.Get("HitDamage"));
            e.actorMethod = Hit;
            return e;
        }

        // Сложность врага из таблицы игры: 3 обычный маг-улитка, 6 маг с лучом, 8 и выше самые сильные.
        public static float Chance(int difficulty)
        {
            if (difficulty <= 3) return 1f;
            if (difficulty == 4) return 0.8f;
            if (difficulty == 5) return 0.6f;
            if (difficulty == 6) return 0.4f;
            if (difficulty == 7) return 0.25f;
            return 0.1f;
        }

        public static void Hit(EffectContext context, Actor target)
        {
            float chance = Chance((int)target.ActorDef.difficultyPoints);
            bool falls = chance >= 1f || UnityEngine.Random.value < chance;
            bool blocking = target.IsBlocking;
            target.ApplyHitDamage(context, Damage);
            Actor source = context.sourceActor;
            if (source == null || !target.IsAlive || !source.IsHostile(target)) return;
            if ((int)context.hitResult == 2 && !blocking) return; // увернулся
            // Immovable в игре стоит у боссов и рыцарей: у них нет падения.
            if (target.IsKnockdown || target.HasTrait(Stats.Immovable)) return;
            if (!falls) { Debug.Log("[StaffMod] resisted " + target.ActorDef.id + " chance=" + chance); return; }
            Vector3 push = target.Position - source.Position;
            push.y = 0f;
            Knockdown.Invoke(target, new object[] { push.normalized * 10f });
            Debug.Log("[StaffMod] knockdown " + target.ActorDef.id);
        }
    }
}
