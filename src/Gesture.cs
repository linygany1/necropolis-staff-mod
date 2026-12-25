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
            public Vector3 Hand, Staff; // Staff: куда смотрит кристалл
            public float Shield; // на сколько градусов отвести от тела руку со щитом
            public Key(float time, Vector3 hand, Vector3 staff, float shield, float lean, float plant)
            {
                Time = time; Hand = hand; Staff = staff; Shield = shield; Lean = lean; Plant = plant;
            }
        }

        const float HitTime = 0.87f, OutLength = 0.28f, InTime = 0.22f;
        const float GripGap = 0.24f;      // левая ладонь ниже правой
        const float ShoulderHeight = 1.32f;

        static readonly Key[] Keys =
        {
            new Key(0f,      new Vector3(0.22f, 1.10f, 0.35f), new Vector3(0f, 0.95f, 0.3f),   0f, 0f, 0f),
            new Key(0.42f,   new Vector3(0.16f, 1.62f, 0.40f), new Vector3(0f, 1f, -0.10f),    18f, -7f, 0f),
            new Key(0.74f,   new Vector3(0.16f, 1.70f, 0.36f), new Vector3(0f, 1f, -0.20f),    24f, -11f, 0f),
            new Key(HitTime, new Vector3(0.24f, 1.14f, 0.46f), new Vector3(0f, 1f, 0.02f),     8f, 16f, 1f),
            new Key(HitTime + 0.25f, new Vector3(0.24f, 1.16f, 0.46f), new Vector3(0f, 1f, 0.02f),     5f, 12f, 1f),
        };

        class Arm { public Transform Shoulder, Elbow, Wrist, Fingers; }

        Actor actor;
        WeaponBody weapon;
        Transform body, weaponBone;
        readonly Transform[] spine = new Transform[3];
        Arm right, left;
        bool leftFree;
        float scale, started;
        float outTime; // когда герой начинает отпускать позу
        float head; // от хвата до верхушки посоха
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

        // Середина кристалла: отсюда выходит луч.
        public Vector3 Crystal { get; private set; }

        // hold: сколько стоять с упёртым посохом после удара.
        public bool Begin(Actor a, WeaponBody w, float hold)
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
            Measure();
            outTime = HitTime + hold;
            started = Time.time;
            hit = false;
            // Блокировка запоминает последнюю скорость, без этого герой на бегу едет дальше.
            a.SetMoveForward(0f, true);
            a.SetMoveStrafe(0f, true);
            a._OnSetAnimLock(1); // на время жеста герой стоит и не бьёт
            return true;
        }

        void Measure()
        {
            float longest = 0f, highest = 0f;
            foreach (MeshFilter f in weapon.GetComponentsInChildren<MeshFilter>())
            {
                if (f.sharedMesh == null || !f.name.StartsWith("sm_")) continue; // без сферы света у кристалла
                Bounds b = f.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1));
                    float along = Vector3.Dot(f.transform.TransformPoint(corner) - weaponBone.position, weaponBone.right);
                    longest = Mathf.Max(longest, along);
                    highest = Mathf.Max(highest, -along);
                }
            }
            tail = Mathf.Clamp(longest, 0.4f, 1.3f);
            head = Mathf.Clamp(highest, 0.5f, 1.5f);
        }

        static Arm FindArm(Dictionary<string, Transform> bones, string side)
        {
            Arm arm = new Arm();
            return bones.TryGetValue("j_" + side + "_shoulder", out arm.Shoulder)
                && bones.TryGetValue("j_" + side + "_elbow", out arm.Elbow)
                && bones.TryGetValue("j_" + side + "_wrist", out arm.Wrist)
                && bones.TryGetValue("j_" + side + "_middle_01", out arm.Fingers) ? arm : null;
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
            if (t >= outTime + OutLength) { actor._OnClearAnimLock(); actor = null; return false; }
            if (hit || t < HitTime) return false;
            hit = true;
            return true;
        }

        // Вызывать после анимации (LateUpdate).
        public void Pose()
        {
            if (!Active || body == null || weaponBone == null) return;
            float t = Time.time - started;
            float weight = Mathf.SmoothStep(0f, 1f, t / InTime) * (1f - Mathf.SmoothStep(0f, 1f, (t - outTime) / OutLength));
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
            Vector3 elbowOut = body.right - body.up * 0.35f;
            Reach(right, hand - wrist * weaponBone.localPosition, elbowOut);
            // Посох можно крутить вокруг его оси: ищем поворот, при котором кисть продолжает предплечье.
            for (int i = 0; i < 4; i++)
            {
                Vector3 fingers = Vector3.ProjectOnPlane(wrist * right.Fingers.localPosition, dir);
                Vector3 forearm = Vector3.ProjectOnPlane(right.Wrist.position - right.Elbow.position, dir);
                float roll = Vector3.Angle(fingers, forearm) * Mathf.Sign(Vector3.Dot(Vector3.Cross(fingers, forearm), dir));
                wrist = Quaternion.AngleAxis(roll, dir) * wrist;
                Reach(right, hand - wrist * weaponBone.localPosition, elbowOut);
            }
            right.Wrist.rotation = wrist;

            Vector3 grip = weaponBone.position;
            float planted = body.position.y + tail - grip.y;
            weaponBone.position = grip + Vector3.up * Mathf.Clamp(planted, -0.68f, 0.3f) * k.Plant; // посох скользит в ладони до земли

            if (leftFree) Reach(left, grip - dir * GripGap * scale - body.right * 0.05f, -body.right - body.up * 0.6f);
            else left.Shoulder.rotation = Quaternion.AngleAxis(-k.Shield, body.forward) * left.Shoulder.rotation; // локоть и кисть не трогаем

            for (int i = 0; i < moved.Length; i++) moved[i].localRotation = Quaternion.Slerp(before[i], moved[i].localRotation, weight);
            weaponBone.localPosition = Vector3.Lerp(weaponBefore, weaponBone.localPosition, weight);
            Crystal = weaponBone.position - weaponBone.right * (head - 0.12f);
        }

        static Key Sample(float t)
        {
            int i = 0;
            while (i < Keys.Length - 2 && t > Keys[i + 1].Time) i++;
            Key a = Keys[i], b = Keys[i + 1];
            float f = Mathf.Clamp01((t - a.Time) / (b.Time - a.Time));
            f = b.Time == HitTime ? f * f : Mathf.SmoothStep(0f, 1f, f); // удар с разгоном
            return new Key(t, Vector3.Lerp(a.Hand, b.Hand, f), Vector3.Lerp(a.Staff, b.Staff, f),
                Mathf.Lerp(a.Shield, b.Shield, f), Mathf.Lerp(a.Lean, b.Lean, f), Mathf.Lerp(a.Plant, b.Plant, f));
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
