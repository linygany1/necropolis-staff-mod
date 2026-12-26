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
        public float Duration; // светильник: сколько горит, перезарядка идёт после этого
        public bool NeedsTarget;
        public bool IsBeam;
        public bool OnSelf; // враг не нужен, поворачиваться не к кому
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
        const ActionDef.IntentType CastIntent = ActionDef.IntentType.I1H; // заряженный удар посохом о землю

        static readonly Power Lamp = new Power("Светильник", 30f, false, false) { OnSelf = true, Duration = 60f };

        static readonly Dictionary<string, Power> Powers = new Dictionary<string, Power>
        {
            // синий, красный, золотой, призрачный
            { "StaffOfUnpronouncable", new Power("Сбивающий луч", 15f, false, true, "Shoot_ShellMageBeam") { Knockdown = true } },
            { "StaffOfBewilderment", new Power("Луч", 60f, false, true, "Shoot_ShellMageBeam") },
            { "StaffOfInscruitable", new Power("Телепорт", 90f, true, false) },
            { "StaffOfWTF", new Power("Призыв", 300f, false, false, "SummonShellmageMinions") { OnSelf = true } },
            // Два посоха Тенерождённых выглядят одинаково, поэтому способность и перезарядка у них общие.
            // У самих врагов ничего не меняется: способностью пользуется только игрок.
            { "ShadowbornBoltStaff", Lamp },
            { "ShadowbornScatterbombStaff", Lamp },
        };

        readonly Dictionary<string, ActionDef> casts = new Dictionary<string, ActionDef>();
        bool isChecked;
        string message;
        float messageUntil;
        Transform beamOrigin;
        readonly Cooldowns cooldowns = new Cooldowns();
        readonly StaffGlow glow = new StaffGlow();
        readonly BeamTint tint = new BeamTint();
        float pressedUntil;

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
                try { StaminaGrowth.Apply(data); }
                catch (Exception e) { Debug.LogError("[StaffMod] stamina growth: " + e); }
                Crossbow.Say = Say;
                try { Crossbow.Apply(data); }
                catch (Exception e) { Debug.LogError("[StaffMod] crossbow: " + e); }
            }
            UpdateCrossbow();
            UpdateSlam();
            CatchBeam();
            tint.Update();
            UpdateGlow();
            if (Input.GetKeyDown(Key)) pressedUntil = Time.time + 0.5f;
            if (Time.time < pressedUntil) TryCast();
            if (Input.GetKeyDown(TestKey)) DropStaffs();
        }

        // Роняет под ноги герою все посохи со способностями и арбалет.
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
            ItemDrop.DeferItemDrop(actor.Position, actor.transform.rotation,
                data.Items.Get("MagicCrossbow").CreateItem(), (ItemDrop.ItemDropType)3, false, true, null);
            Say("Посохи и арбалет под ногами");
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
            if (weapon == null) return;
            if (slam.Active) glow.Set(slam.Glow);
            else glow.Set(cooldowns.Glow(power), cooldowns.Lamp(power), cooldowns.BlinkPhase(power));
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

            float left = cooldowns.Left(power);
            if (left > power.Cooldown)
            {
                Say(power.Title + ": горит ещё " + Clock(left - power.Cooldown));
                return;
            }
            if (left > 0f)
            {
                cooldowns.Blink();
                Say(power.Title + ": перезарядка " + Clock(left));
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

            if (!slam.Begin(actor, weapon, power.IsBeam ? BeamTime : 0.25f)) { Say(power.Title + ": персонаж не поддерживается"); return; }
            slamCast = cast; slamWeapon = weapon; slamActor = actor; slamTarget = actor.TargetActor;
            if (cam != null && !power.OnSelf) cam.ApplyAimAssist(actor.transform.forward, weapon); // повернуться к врагу
            Debug.Log("[StaffMod] cast " + staff + " by " + actor.ActorDef.id);
        }

        const float BeamTime = 0.45f; // сколько горит луч
        readonly RaiseAndSlam slam = new RaiseAndSlam();
        ActionDef slamCast;
        WeaponBody slamWeapon;
        Actor slamActor, slamTarget;

        void UpdateCrossbow()
        {
            try { Crossbow.Update(); }
            catch (Exception e) { Debug.LogError("[StaffMod] crossbow: " + e); }
        }

        void LateUpdate()
        {
            UpdateCrossbow();
            try { slam.Pose(); }
            catch (Exception e) { Debug.LogError("[StaffMod] gesture: " + e); }
            try { UpdateBeam(); }
            catch (Exception e) { Debug.LogError("[StaffMod] beam: " + e); StopBeam(); }
            try { StaminaGrowth.Update(); }
            catch (Exception e) { Debug.LogError("[StaffMod] stamina growth: " + e); }
        }

        void UpdateSlam()
        {
            if (!slam.Update()) return;
            string staff = slamWeapon.ItemDef.id;
            Power power = Powers[staff];
            CameraShakeEmitter.DoShake(slamActor.Position, 0.6f);
            if (power.NeedsTarget)
            {
                if (slamTarget == null || !slamTarget.IsAlive) { Say(power.Title + ": нет цели"); return; }
                if (!TeleportTo(slamActor, slamTarget)) return; // не прыгнули, перезарядку не тратим
            }
            else if (power.IsBeam) StartBeam(power);
            else GameEffectManager.ApplyEffects(slamCast.triggerEffects, slamActor, slamWeapon, slamCast, null, slamActor.Position);
            cooldowns.Start(power);
            Debug.Log("[StaffMod] done: " + staff);
        }

        static readonly System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        static readonly System.Reflection.FieldInfo StateTag = typeof(Actor).GetField("currentBaseAnimStateTag", Private);
        static readonly System.Reflection.FieldInfo AttackTag = typeof(Actor).GetField("tagIdAttack", Private);
        static readonly System.Reflection.FieldInfo LaserSource = typeof(Laser).GetField("sourceTransform", Private);
        static readonly System.Reflection.FieldInfo LaserDirection = typeof(Laser).GetField("direction", Private);
        static readonly System.Reflection.FieldInfo LaserStart = typeof(Laser).GetField("startRotation", Private);

        static readonly System.Reflection.MethodInfo LaserUpdate = typeof(Laser).GetMethod("LateUpdate", Private);

        Laser beam;
        float beamEnd;
        Power beamPower; // не пусто, пока ждём появления луча

        void StartBeam(Power power)
        {
            StopBeam();
            if (beamOrigin == null)
            {
                beamOrigin = new GameObject("StaffMod beam").transform;
                DontDestroyOnLoad(beamOrigin.gameObject);
            }
            beamOrigin.position = slam.Crystal;
            beamOrigin.rotation = Quaternion.LookRotation(BeamDirection(slamActor, beamOrigin.position));
            GameEffectManager.ApplyEffects(slamCast.triggerEffects, slamActor, slamWeapon, slamCast, null, beamOrigin.position);
            beamPower = power;
            beamEnd = Time.time + BeamTime;
            CatchBeam();
        }

        // Луч появляется чуть позже вызова. Подхватываем его раньше, чем он сам себя погасит.
        void CatchBeam()
        {
            if (beamPower == null) return;
            if (Time.time >= beamEnd || !slam.Active || slamActor == null || slamWeapon == null)
            {
                beamPower = null;
                Debug.LogError("[StaffMod] no beam");
                return;
            }
            Laser found = FindLaser(slamWeapon);
            if (found == null) return;
            beam = found;
            slamWeapon.RemoveStrikeListener(beam);
            // Луч выходит из кристалла, а не из руки.
            LaserSource.SetValue(beam, beamOrigin);
            LaserStart.SetValue(beam, beamOrigin.rotation);
            LaserDirection.SetValue(beam, beamOrigin.forward);
            beam.enabled = false; // обновляем его сами в UpdateBeam
            beamEnd = Time.time + BeamTime;
            if (beamPower.Knockdown) tint.Apply(beam);
            beamPower = null;
            Debug.Log("[StaffMod] beam started: " + slamWeapon.ItemDef.id);
        }

        // Игра гасит луч, как только герой не "атакует". Обычной атаки в жесте нет,
        // поэтому признак атаки подставляется только на время обновления самого луча.
        void UpdateBeam()
        {
            CatchBeam();
            if (beam == null) return;
            if (Time.time >= beamEnd || !slam.Active || slamActor == null || slamWeapon == null
                || beam.sourceWeapon != slamWeapon || !beam.gameObject.activeInHierarchy) { StopBeam(); return; }
            beamOrigin.position = slam.Crystal;
            object real = StateTag.GetValue(slamActor);
            StateTag.SetValue(slamActor, AttackTag.GetValue(slamActor));
            try { LaserUpdate.Invoke(beam, null); }
            finally { StateTag.SetValue(slamActor, real); }
        }

        void StopBeam()
        {
            if (beam == null) return;
            Laser old = beam;
            beam = null;
            old.enabled = true; // луч общий с магами и вернётся в запас
            if (old.gameObject.activeInHierarchy) old.OnSourceDespawn(); // погасить сразу
        }

        static Laser FindLaser(WeaponBody weapon)
        {
            foreach (Laser laser in FindObjectsOfType<Laser>())
                if (laser.sourceWeapon == weapon) return laser;
            return null;
        }

        // В захваченную цель, иначе в ближайшего врага перед героем, иначе туда, куда смотрит камера.
        static Vector3 BeamDirection(Actor actor, Vector3 from)
        {
            Vector3 forward = actor.Body.transform.forward;
            Actor target = actor.TargetActor;
            if (target == null || !target.IsAlive || Vector3.Angle(forward, Vector3.ProjectOnPlane(target.Position - actor.Position, Vector3.up)) > 80f)
            {
                TargetableObject found = actor.ScanForBestTarget(actor.Position + Vector3.up * actor.Height * 0.6f, forward, actor.Radius,
                    null, false, false, Vector3.zero, 30f, 30f, 45f);
                target = found != null ? found.actor : null;
            }
            if (target != null) return target.Position + Vector3.up * target.Height * 0.5f - from;
            if (ThirdPersonCameraControl.HasInstance && ThirdPersonCameraControl.Instance.CharacterActor == actor)
                return ThirdPersonCameraControl.Instance.RaycastAimTarget(from, 8f) - from;
            return forward;
        }

        // Те же расстояния, что у игрового TeleportClose, но без его задержки 0,25 с.
        bool TeleportTo(Actor actor, Actor target)
        {
            Vector3 before = actor.Position;
            float touch = actor.Radius + target.Radius;
            // Место игра ищет случайно и иногда не находит с первого раза.
            for (int i = 0; i < 4 && (actor.Position - before).sqrMagnitude < 0.01f; i++)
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

        static string Clock(float seconds)
        {
            int sec = Mathf.CeilToInt(seconds);
            return (sec / 60) + ":" + (sec % 60).ToString("00");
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
        readonly Dictionary<Power, float> readyAt = new Dictionary<Power, float>();

        public void Start(Power power) { readyAt[power] = Time.time + power.Duration + power.Cooldown; }
        public void Clear() { readyAt.Clear(); blinkAt = -10f; }

        // Нажали, а посох ещё разряжен: кристалл тускло мигнёт.
        const float BlinkRise = 0.1f, BlinkFall = 0.4f;
        float blinkAt = -10f;

        public void Blink() { if (Time.time - blinkAt > BlinkRise + BlinkFall) blinkAt = Time.time; }

        public float BlinkPhase(Power power)
        {
            float left = Left(power);
            if (left <= 0f || left > power.Cooldown) return 0f;
            float t = Time.time - blinkAt;
            float k = t < BlinkRise ? t / BlinkRise : 1f - (t - BlinkRise) / BlinkFall;
            return Mathf.Clamp01(k);
        }

        public float Left(Power power)
        {
            float t;
            return readyAt.TryGetValue(power, out t) ? Mathf.Max(0f, t - Time.time) : 0f;
        }

        // Светильник: 1, пока горит, с плавным началом и концом.
        public float Lamp(Power power)
        {
            if (power.Duration <= 0f) return 0f;
            float burn = Left(power) - power.Cooldown;
            return burn <= 0f ? 0f : Mathf.Clamp01(Mathf.Min((power.Duration - burn) / 0.4f, burn / 2f));
        }

        // 0 сразу после применения, до 0,45 к концу перезарядки, вспышка до 3 и ровная 1, когда готово.
        // Светильник, пока разряжен, светит ровно вполсилы.
        public float Glow(Power power)
        {
            float t;
            if (!readyAt.TryGetValue(power, out t)) return 1f;
            float left = t - Time.time;
            if (left > 0f)
            {
                float blink = BlinkPhase(power);
                if (power.Duration > 0f) return Mathf.Lerp(Mathf.Lerp(0.5f, 1f, Lamp(power)), 0.85f, blink);
                float charge = 0.45f * (1f - left / power.Cooldown);
                return Mathf.Lerp(charge, 0.4f + 0.6f * charge, blink); // вспышка всегда тусклее готового посоха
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
        readonly List<float> ranges = new List<float>();
        float lampNow;

        // Самый большой радиус света у остальных посохов игры 5, у светильника вдвое больше.
        const float LampRange = 10f;
        const float LampGlow = 2.5f, LampLight = 0.8f; // прибавка к яркости кристалла и света
        // Свой кристалл у призрачного посоха тёмный, и обычное мигание на нём не видно.
        static readonly Color GhostBlink = new Color(0.4f, 1.6f, 1.3f, 0f);
        static readonly System.Reflection.FieldInfo LightRange = typeof(NecroLight).GetField("m_Range",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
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
            renderers.Clear(); colors.Clear(); lights.Clear(); intensities.Clear(); ranges.Clear();
            held = weapon;
            if (weapon == null) return;
            foreach (MeshRenderer r in weapon.GetComponentsInChildren<MeshRenderer>(true))
            {
                Material m = r.sharedMaterial;
                if (m == null || !m.HasProperty("_EmissionColor")) continue;
                // У посоха Тенерождённых другой материал: древко в нём не светится, и трогать его не надо.
                if (!m.HasProperty("_PrimaryColor") && m.GetColor("_EmissionColor").maxColorComponent < 0.01f) continue;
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
                ranges.Add(LightRange == null ? 0f : (float)LightRange.GetValue(l));
            }
        }

        public void Set(float k, float lamp = 0f, float blink = 0f)
        {
            for (int i = 0; i < renderers.Count; i++)
            {
                if (renderers[i] == null) continue;
                renderers[i].GetPropertyBlock(block);
                block.SetColor("_EmissionColor", colors[i] * (k + LampGlow * lamp) + (ghost ? GhostBlink * blink : Color.clear));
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
                LightIntensity.SetValue(lights[i], intensities[i] * (k + LampLight * lamp + (ghost ? 0.3f * blink : 0f)));
                if (lamp != lampNow && ranges[i] > 2f) // маленький свет у самого кристалла не трогаем
                {
                    LightRange.SetValue(lights[i], Mathf.Lerp(ranges[i], LampRange, lamp));
                    lights[i].GetComponent<MeshFilter>().sharedMesh = lights[i].GetMesh();
                }
                lights[i].UpdateShaderParams();
            }
            lampNow = lamp;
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
