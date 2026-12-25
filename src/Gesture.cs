using System.Collections.Generic;
using Necro;
using UnityEngine;

namespace StaffModCore
{
    // Свой жест без файлов анимации: после обычной анимации мод сам ставит руки, спину и посох.
    // Поднять посох, задержать, ударить нижним концом о землю.
    public class RaiseAndSlam
    {
        // Точки в метрах относительно ног героя ростом с Blackguard: x вправо, y вверх, z вперёд.
        struct Key
        {
            public float Time, Lean, Plant; // Plant 1: нижний конец посоха стоит на земле
            public Vector3 Hand, Staff, Free; // Staff: куда смотрит кристалл, Free: левая рука, если занята щитом
            public Key(float time, Vector3 hand, Vector3 staff, Vector3 free, float lean, float plant)
            {
                Time = time; Hand = hand; Staff = staff; Free = free; Lean = lean; Plant = plant;
            }
        }

        const float HitTime = 0.87f, OutTime = 1.12f, EndTime = 1.4f, InTime = 0.22f;
        const float GripGap = 0.24f;      // левая ладонь ниже правой
        const float ShoulderHeight = 1.32f;

        static readonly Key[] Keys =
        {
            new Key(0f,      new Vector3(0.22f, 1.10f, 0.35f), new Vector3(0f, 0.95f, 0.3f),   new Vector3(-0.45f, 1.05f, 0.25f), 0f, 0f),
            new Key(0.42f,   new Vector3(0.12f, 1.72f, 0.26f), new Vector3(0f, 1f, -0.10f),    new Vector3(-0.55f, 1.45f, 0.15f), -7f, 0f),
            new Key(0.74f,   new Vector3(0.12f, 1.80f, 0.20f), new Vector3(0f, 1f, -0.20f),    new Vector3(-0.60f, 1.55f, 0.10f), -11f, 0f),
            new Key(HitTime, new Vector3(0.27f, 0.98f, 0.42f), new Vector3(0f, 1f, 0.02f),     new Vector3(-0.55f, 1.00f, -0.10f), 16f, 1f),
            new Key(OutTime, new Vector3(0.27f, 1.00f, 0.42f), new Vector3(0f, 1f, 0.02f),     new Vector3(-0.50f, 1.00f, -0.05f), 12f, 1f),
        };

        class Arm { public Transform Shoulder, Elbow, Wrist; }

        Actor actor;
        WeaponBody weapon;
        Transform body, weaponBone;
        readonly Transform[] spine = new Transform[3];
        Arm right, left;
        bool leftFree;
        float scale, started;
        float tail; // от хвата до нижнего конца посоха
        bool hit;

        public bool Active { get { return actor != null; } }

        // Кристалл разгорается, пока посох поднят, и ярче всего светит в момент удара.
        public float Glow
        {
            get
            {
                float t = Time.time - started;
                return t < HitTime ? 1f + 2f * Mathf.Clamp01((t - 0.2f) / 0.6f) : 3f;
            }
        }

        public bool Begin(Actor a, WeaponBody w)
        {
            Dictionary<string, Transform> bones = new Dictionary<string, Transform>();
            foreach (Transform t in a.Body.GetComponentsInChildren<Transform>())
                if (t.name.StartsWith("j_") && !bones.ContainsKey(t.name)) bones[t.name] = t;
            right = FindArm(bones, "r");
            left = FindArm(bones, "l");
            if (right == null || left == null || !bones.TryGetValue("j_r_weapon", out weaponBone)) return false;
            for (int i = 0; i < 3; i++)
                if (!bones.TryGetValue("j_spine_0" + (i + 1), out spine[i])) return false;
            if (weaponBone.parent != right.Wrist) return false;

            actor = a; weapon = w; body = a.Body.transform;
            leftFree = Inventory.Get(a.gameObject, true).GetActiveEquippedFromBone("j_l_weapon", true) == null;
            scale = body.InverseTransformPoint(spine[2].position).y / ShoulderHeight;
            tail = MeasureTail();
            started = Time.time;
            hit = false;
            a._OnSetAnimLock(1); // на время жеста герой стоит и не бьёт
            return true;
        }

        float MeasureTail()
        {
            float longest = 0f;
            foreach (MeshFilter f in weapon.GetComponentsInChildren<MeshFilter>())
            {
                if (f.sharedMesh == null || !f.name.StartsWith("sm_")) continue; // без сферы света у кристалла
                Bounds b = f.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1));
                    float along = Vector3.Dot(f.transform.TransformPoint(corner) - weaponBone.position, weaponBone.right);
                    longest = Mathf.Max(longest, along);
                }
            }
            return Mathf.Clamp(longest, 0.4f, 1.3f);
        }

        static Arm FindArm(Dictionary<string, Transform> bones, string side)
        {
            Arm arm = new Arm();
            return bones.TryGetValue("j_" + side + "_shoulder", out arm.Shoulder)
                && bones.TryGetValue("j_" + side + "_elbow", out arm.Elbow)
                && bones.TryGetValue("j_" + side + "_wrist", out arm.Wrist) ? arm : null;
        }

        // true один раз, в момент удара о землю.
        public bool Update()
        {
            if (!Active) return false;
            bool struck = !actor.IsAlive || actor.IsStagger || actor.IsKnockdown;
            if (struck || weapon == null || body == null || weaponBone == null)
            {
                if (!struck) actor._OnClearAnimLock(); // если сбили, блокировкой дальше управляет сама игра
                actor = null;
                Debug.Log("[StaffMod] gesture interrupted");
                return false;
            }
            float t = Time.time - started;
            if (t >= EndTime) { actor._OnClearAnimLock(); actor = null; return false; }
            if (hit || t < HitTime) return false;
            hit = true;
            return true;
        }

        // Вызывать после анимации (LateUpdate).
        public void Pose()
        {
            if (!Active || body == null || weaponBone == null) return;
            float t = Time.time - started;
            float weight = Mathf.SmoothStep(0f, 1f, t / InTime) * (1f - Mathf.SmoothStep(0f, 1f, (t - OutTime) / (EndTime - OutTime)));
            Key k = Sample(t);

            Transform[] moved = { spine[0], spine[1], spine[2], right.Shoulder, right.Elbow, right.Wrist, left.Shoulder, left.Elbow, left.Wrist, weaponBone };
            Quaternion[] before = new Quaternion[moved.Length];
            for (int i = 0; i < moved.Length; i++) before[i] = moved[i].localRotation;
            Vector3 weaponBefore = weaponBone.localPosition;

            foreach (Transform s in spine) s.rotation = Quaternion.AngleAxis(k.Lean / 3f, body.right) * s.rotation;

            Vector3 hand = body.TransformPoint(k.Hand * scale);
            Vector3 dir = body.TransformDirection(k.Staff).normalized;
            Quaternion staff = Quaternion.FromToRotation(-weaponBone.right, dir) * weaponBone.rotation;
            Quaternion wrist = staff * Quaternion.Inverse(weaponBone.localRotation);
            Reach(right, hand - wrist * weaponBone.localPosition, body.right - body.up * 0.6f);
            right.Wrist.rotation = wrist;

            Vector3 grip = weaponBone.position;
            float planted = body.position.y + tail - grip.y;
            weaponBone.position = grip + Vector3.up * Mathf.Clamp(planted, -0.5f, 0.3f) * k.Plant; // посох скользит в ладони до земли

            if (leftFree) Reach(left, grip - dir * GripGap * scale - body.right * 0.05f, -body.right - body.up * 0.6f);
            else Reach(left, body.TransformPoint(k.Free * scale), -body.right - body.up * 0.6f);

            for (int i = 0; i < moved.Length; i++) moved[i].localRotation = Quaternion.Slerp(before[i], moved[i].localRotation, weight);
            weaponBone.localPosition = Vector3.Lerp(weaponBefore, weaponBone.localPosition, weight);
        }

        static Key Sample(float t)
        {
            int i = 0;
            while (i < Keys.Length - 2 && t > Keys[i + 1].Time) i++;
            Key a = Keys[i], b = Keys[i + 1];
            float f = Mathf.Clamp01((t - a.Time) / (b.Time - a.Time));
            f = b.Time == HitTime ? f * f : Mathf.SmoothStep(0f, 1f, f); // удар с разгоном
            return new Key(t, Vector3.Lerp(a.Hand, b.Hand, f), Vector3.Lerp(a.Staff, b.Staff, f),
                Vector3.Lerp(a.Free, b.Free, f), Mathf.Lerp(a.Lean, b.Lean, f), Mathf.Lerp(a.Plant, b.Plant, f));
        }

        // Сгибает руку так, чтобы кисть попала в точку, а локоть смотрел в сторону pole.
        static void Reach(Arm arm, Vector3 target, Vector3 pole)
        {
            Vector3 s = arm.Shoulder.position;
            float upper = (arm.Elbow.position - s).magnitude, fore = (arm.Wrist.position - arm.Elbow.position).magnitude;
            Vector3 to = target - s;
            float d = Mathf.Clamp(to.magnitude, Mathf.Abs(upper - fore) + 0.01f, (upper + fore) * 0.995f);
            Vector3 n = to.normalized;
            Vector3 side = (pole - n * Vector3.Dot(pole, n)).normalized;
            float along = (d * d + upper * upper - fore * fore) / (2f * d);
            Vector3 elbow = s + n * along + side * Mathf.Sqrt(Mathf.Max(0f, upper * upper - along * along));
            arm.Shoulder.rotation = Quaternion.FromToRotation(arm.Elbow.position - s, elbow - s) * arm.Shoulder.rotation;
            arm.Elbow.rotation = Quaternion.FromToRotation(arm.Wrist.position - arm.Elbow.position, s + n * d - arm.Elbow.position) * arm.Elbow.rotation;
        }
    }
}
