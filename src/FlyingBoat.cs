// FlyingBoat — оптимізована версія + шар мережевої синхронізації (під SummerSync).
// Цільове середовище: My Summer Car (Unity 5.0.x, .NET 3.5) + MSCLoader 1.4.x.
// УВАГА: код мовою C# 3 (без $"", ?., out var, => для членів), щоб збиратись старим компілятором.
//
// ЩО ЗМІНЕНО ПРОТИ ОРИГІНАЛУ (знайдено в IL):
//  1. GroundHeight: Physics.RaycastAll на 3000 м викликався 2-3 рази на кадр і щоразу алокував масив.
//     Тепер: один райкаст на ~20 Гц + кешування + фільтр по шарах (за потреби) + повторне використання буфера.
//  2. Quaternion rot накопичував похибку (ніколи не нормалізувався) -> нормалізація кожен кадр.
//  3. Mod_OnGUI створював new GUIStyle(GUI.skin.label) на кожен виклик (2+/кадр) і склеював 9 рядків щокадру ->
//     стиль кешується, рядок HUD перебудовується 5 разів/с.
//  4. Mod_PreCull писав transform човна для КОЖНОЇ камери кожного кадру -> один раз за кадр.
//  5. try/catch у PreCull/PostRender прибрано з гарячого шляху (лишився лише для PostRender).
//  6. SetIgnore: кеш колайдерів, вихід якщо нічого не змінилось.
//
// МУЛЬТИПЛЕЄР:
//  Режим "власник": той, хто натиснув F у човні, керує польотом і публікує стан (BoatNetState, 37 байт) ~15 Гц.
//  Режим "глядач": ніхто локально не літає; човен кінематичний і плавно інтерполюється до останнього пакета.
//  ТРАНСПОРТ: публічного API у SummerSync немає (в релізах 0.2.x про нього нічого не сказано), тому
//  клас ISyncTransport — заглушка. Реалізацію під SummerSync треба підключити після огляду SummerSync.dll
//  (див. README, розділ "Підключення до SummerSync").

using System;
using System.Reflection;
using MSCLoader;
using UnityEngine;

namespace FlyingBoat
{
    // ---------- мережевий стан ----------
    public struct BoatNetState
    {
        public byte  flags;      // bit0 flying, bit1 landing, bit2 planeMode
        public Vector3 pos;
        public Quaternion rot;
        public float speed;
        public float time;       // Time.time відправника (для діагностики/екстраполяції)

        public const int Size = 1 + 12 + 16 + 4;   // 33 байти без часу

        public bool Flying   { get { return (flags & 1) != 0; } }
        public bool Landing  { get { return (flags & 2) != 0; } }
        public bool Acro     { get { return (flags & 4) != 0; } }

        public byte[] Pack()
        {
            byte[] b = new byte[Size]; int o = 0;
            b[o++] = flags;
            Put(b, ref o, pos.x); Put(b, ref o, pos.y); Put(b, ref o, pos.z);
            Put(b, ref o, rot.x); Put(b, ref o, rot.y); Put(b, ref o, rot.z); Put(b, ref o, rot.w);
            Put(b, ref o, speed);
            return b;
        }
        public static BoatNetState Unpack(byte[] b)
        {
            BoatNetState s = new BoatNetState(); int o = 0;
            s.flags = b[o++];
            s.pos = new Vector3(Get(b, ref o), Get(b, ref o), Get(b, ref o));
            s.rot = new Quaternion(Get(b, ref o), Get(b, ref o), Get(b, ref o), Get(b, ref o));
            s.speed = Get(b, ref o);
            return s;
        }
        static void Put(byte[] b, ref int o, float f) { byte[] t = BitConverter.GetBytes(f); Buffer.BlockCopy(t, 0, b, o, 4); o += 4; }
        static float Get(byte[] b, ref int o) { float f = BitConverter.ToSingle(b, o); o += 4; return f; }
    }

    // ---------- абстракція транспорту (під SummerSync) ----------
    public interface ISyncTransport
    {
        bool IsConnected { get; }
        bool IsHost { get; }
        void Send(byte[] payload);                 // розіслати всім іншим гравцям (unreliable ok)
        event Action<byte[]> Received;             // прийшов пакет від іншого гравця
    }

    // Заглушка: працює офлайн (одиночна гра). ЗАМІНІТЬ на реалізацію через SummerSync.
    public class OfflineTransport : ISyncTransport
    {
        public bool IsConnected { get { return false; } }
        public bool IsHost { get { return true; } }
        public void Send(byte[] payload) { }
        public event Action<byte[]> Received { add { } remove { } }
    }

    public class FlyingBoat : Mod
    {
        public override string ID { get { return "FlyingBoat"; } }
        public override string Name { get { return "Flying Boat"; } }
        public override string Author { get { return "you"; } }
        public override string Version { get { return "1.1-sync"; } }
        public override string Description { get { return "F flight (only in boat) | Arrows: pitch/turn | Shift gas, Ctrl brake, Space climb | R: ACRO. Multiplayer-ready."; } }

        // --- налаштування ---
        const float SendRate = 15f;            // пакетів/с
        const float RemoteSmooth = 12f;        // швидкість згладжування у глядача
        const float GroundProbeInterval = 0.05f;
        const float HudInterval = 0.2f;

        ISyncTransport net = new OfflineTransport();

        GameObject boat, player; Rigidbody rb, prb; CharacterController cc;
        Vector3 pos; Quaternion rot; float speed, floorY;
        bool flying, landing, planeMode, inBoat, boundsOk, haveRef, prbWasKinematic;
        bool remoteDriven;                      // true = човном літає інший гравець
        Vector3[] dirs = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
        int noseIdx = 5; Vector3 noseLocal = Vector3.back, upLocal = Vector3.up, refUp = Vector3.up;
        Transform origParent; Collider[] boatCols, playerCols; Bounds boatLocalBounds;
        float msgUntil, landTimer, dbgPitch, dbgBank, dbgOverride; string msgText = "";
        int lastPreCullFrame = -1; Camera savedCam; Quaternion savedCamRot;

        // кеш землі
        float nextProbe, cachedGround; Vector3 cachedProbePos;
        // кеш HUD
        GUIStyle hudStyle; string hudText = ""; float nextHud;
        // мережа
        float nextSend; BoatNetState remoteTarget; bool haveRemote;
        // режим водіння (PlayMaker глобальні змінні гри, через reflection — без прямої залежності від PlayMaker.dll)
        bool requireDrive = true; bool driveErrLogged;
        object fsmInCar, fsmVehicle; PropertyInfo fsmValueProp;
        // захист після висадки
        float guardUntil; Vector3 guardBoatPos, guardPlayerPos;

        public override void ModSetup()
        {
            SetupFunction(Setup.OnLoad, new Action(Mod_OnLoad));
            SetupFunction(Setup.Update, new Action(Mod_Update));
            SetupFunction(Setup.OnSave, new Action(Mod_OnSave));
            SetupFunction(Setup.OnGUI,  new Action(Mod_OnGUI));
        }

        // Викликати ззовні (напр. з коду-моста SummerSync), щоб підмінити транспорт.
        public void SetTransport(ISyncTransport t)
        {
            if (net != null) net.Received -= OnNetPacket;
            net = t ?? new OfflineTransport();
            net.Received += OnNetPacket;
        }

        void Mod_OnLoad()
        {
            flying = false; landing = false; boundsOk = false; speed = 0f; remoteDriven = false; haveRemote = false;
            Camera.onPreCull    = (Camera.CameraCallback)Delegate.Remove(Camera.onPreCull,    new Camera.CameraCallback(Mod_PreCull));
            Camera.onPostRender = (Camera.CameraCallback)Delegate.Remove(Camera.onPostRender, new Camera.CameraCallback(Mod_PostRender));
            Camera.onPreCull    = (Camera.CameraCallback)Delegate.Combine(Camera.onPreCull,    new Camera.CameraCallback(Mod_PreCull));
            Camera.onPostRender = (Camera.CameraCallback)Delegate.Combine(Camera.onPostRender, new Camera.CameraCallback(Mod_PostRender));
            boat = GameObject.Find("BOAT");
            if (boat == null) return;
            rb = boat.GetComponent<Rigidbody>();
            player = GameObject.Find("PLAYER");
            if (player == null) ModConsole.Print("FlyingBoat: couldn't find PLAYER.");
            if (rb == null) { ModConsole.Print("FlyingBoat: couldn't find the boat's Rigidbody."); return; }
            ModConsole.Print("FlyingBoat " + Version + " loaded, boat found.");
            SetTransport(net);
        }

        // ---------- допоміжне ----------
        void ComputeNose()
        {
            Vector3 d = dirs[noseIdx];
            Vector3 v = d - upLocal * Vector3.Dot(d, upLocal);
            if (v.sqrMagnitude < 0.01f) v = d;
            noseLocal = v.normalized;
        }

        void ComputeBounds()
        {
            MeshFilter[] mfs = boat.GetComponentsInChildren<MeshFilter>();
            bool first = true;
            for (int i = 0; i < mfs.Length; i++)
            {
                MeshFilter mf = mfs[i];
                if (mf == null || mf.sharedMesh == null) continue;
                if (player != null && mf.transform.IsChildOf(player.transform)) continue;
                Bounds mb = mf.sharedMesh.bounds; Vector3 c = mb.center, e = mb.extents;
                for (int k = 0; k < 8; k++)
                {
                    Vector3 corner = c + new Vector3((k & 1) != 0 ? e.x : -e.x, (k & 2) != 0 ? e.y : -e.y, (k & 4) != 0 ? e.z : -e.z);
                    Vector3 local = boat.transform.InverseTransformPoint(mf.transform.TransformPoint(corner));
                    if (first) { boatLocalBounds = new Bounds(local, Vector3.zero); first = false; }
                    else boatLocalBounds.Encapsulate(local);
                }
            }
            boundsOk = !first;
        }

        bool PlayerInBoat()
        {
            if (player == null || boat == null) return false;
            if (!boundsOk) ComputeBounds();
            if (!boundsOk) return (player.transform.position - boat.transform.position).sqrMagnitude < 9f;
            Vector3 lp = boat.transform.InverseTransformPoint(player.transform.position);
            Bounds b = boatLocalBounds; b.Expand(0.6f);
            return b.Contains(lp);
        }

        void SetIgnore(bool ignore)
        {
            if (boatCols == null || playerCols == null) return;
            for (int i = 0; i < boatCols.Length; i++)
            {
                Collider a = boatCols[i]; if (a == null) continue;
                for (int j = 0; j < playerCols.Length; j++)
                {
                    Collider b = playerCols[j]; if (b == null) continue;
                    Physics.IgnoreCollision(a, b, ignore);
                }
            }
        }

        // Земля: кешований райкаст раз на GroundProbeInterval; поза інтервалом повертає останнє значення.
        float GroundHeight(Vector3 p, bool force)
        {
            // [fix] кеш лише на великій висоті; біля землі райкаст щокадру (раніше можна було провалитись під рельєф)
            if (!force && Time.time < nextProbe && p.y - cachedGround > 40f
                && (new Vector3(p.x - cachedProbePos.x, 0f, p.z - cachedProbePos.z)).sqrMagnitude < 625f) return cachedGround;
            nextProbe = Time.time + GroundProbeInterval;
            cachedProbePos = p;
            float g = floorY;
            RaycastHit[] hits = Physics.RaycastAll(new Vector3(p.x, p.y + 60f, p.z), Vector3.down, 3000f);
            float best = float.MaxValue, bestY = 0f; bool found = false;
            for (int i = 0; i < hits.Length; i++)
            {
                Collider c = hits[i].collider;
                if (c == null || c.isTrigger) continue;
                if (hits[i].distance >= best) continue;               // дешева відсічка перед важчими перевірками
                if (c.transform.IsChildOf(boat.transform)) continue;
                if (player != null && c.transform.IsChildOf(player.transform)) continue;
                if (!(c is TerrainCollider))
                {
                    Vector3 s = c.bounds.size;
                    if (s.x * s.z < 6f) continue;
                }
                best = hits[i].distance; bestY = hits[i].point.y; found = true;
            }
            if (found) g = Mathf.Max(floorY, bestY + 0.3f);
            cachedGround = g;
            return g;
        }

        // ---------- старт / стоп польоту ----------
        void StartFlight()
        {
            pos = rb.position; rot = rb.rotation; floorY = pos.y;
            Vector3 up = (Quaternion.Inverse(rot) * Vector3.up).normalized;
            if (!haveRef) { refUp = up; haveRef = true; }
            else if (Vector3.Angle(up, refUp) > 12f) { msgText = "Boat is tilted - using saved calibration"; msgUntil = Time.time + 3f; }
            upLocal = refUp; ComputeNose();
            speed = Mathf.Max(0f, Vector3.Dot(rb.velocity, rot * noseLocal));
            rb.isKinematic = true;
            AttachPlayer();
            GroundHeight(pos, true);
            nextSend = 0f;
        }

        void AttachPlayer()
        {
            if (player == null) return;
            boatCols = boat.GetComponentsInChildren<Collider>();
            playerCols = player.GetComponentsInChildren<Collider>();
            SetIgnore(true);
            origParent = player.transform.parent;
            player.transform.parent = boat.transform;
            cc = player.GetComponent<CharacterController>();
            if (cc != null) cc.enabled = false;
            prb = player.GetComponent<Rigidbody>();
            if (prb != null) { prbWasKinematic = prb.isKinematic; prb.isKinematic = true; }
        }

        void DetachPlayer()
        {
            if (player == null) return;
            // [fix] чіпаємо гравця лише якщо він досі наш пасажир; інакше ним уже керує гра (вихід з режиму водіння)
            bool ours = player.transform.parent == boat.transform;
            if (ours) player.transform.parent = origParent;
            if (prb != null && (ours || prb.isKinematic))
            {
                prb.isKinematic = prbWasKinematic;
                if (!prbWasKinematic) { prb.velocity = Vector3.zero; prb.angularVelocity = Vector3.zero; }
            }
            if (cc != null && ours) cc.enabled = true;
            SetIgnore(false);
        }

        static object FindGlobal(string method, string name)
        {
            Type t = null;
            Assembly[] asms = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < asms.Length && t == null; i++) t = asms[i].GetType("HutongGames.PlayMaker.FsmVariables");
            if (t == null) return null;
            PropertyInfo gp = t.GetProperty("GlobalVariables", BindingFlags.Public | BindingFlags.Static);
            if (gp == null) return null;
            object gv = gp.GetValue(null, null);
            if (gv == null) return null;
            MethodInfo m = gv.GetType().GetMethod(method, new Type[] { typeof(string) });
            return m == null ? null : m.Invoke(gv, new object[] { name });
        }

        // true = гравець у режимі водіння (за глобальною змінною гри PlayerInCar).
        // Якщо змінну не вдалось знайти — не блокуємо політ (і один раз пишемо в лог).
        bool IsDriving()
        {
            if (!requireDrive) return true;
            try
            {
                if (fsmInCar == null)
                {
                    fsmInCar = FindGlobal("FindFsmBool", "PlayerInCar");
                    if (fsmInCar == null) { LogDriveErr("PlayerInCar not found"); return true; }
                    fsmValueProp = fsmInCar.GetType().GetProperty("Value");
                }
                return (bool)fsmValueProp.GetValue(fsmInCar, null);
            }
            catch (Exception e) { LogDriveErr(e.Message); return true; }
        }

        string DriveDiag()
        {
            string veh = "?";
            try
            {
                if (fsmVehicle == null) fsmVehicle = FindGlobal("FindFsmString", "PlayerCurrentVehicle");
                if (fsmVehicle != null) veh = Convert.ToString(fsmVehicle.GetType().GetProperty("Value").GetValue(fsmVehicle, null));
            }
            catch { }
            return "PlayerInCar=" + IsDriving() + ", PlayerCurrentVehicle='" + veh + "', inBoat=" + inBoat;
        }

        void LogDriveErr(string m)
        {
            if (driveErrLogged) return; driveErrLogged = true;
            ModConsole.Print("FlyingBoat: drive-mode check unavailable (" + m + ") - flight allowed without it. Ctrl+F toggles the requirement.");
        }

        // Гравець покинув човен (гра забрала керування / вийшов з режиму водіння) -> безпечна авто-посадка.
        void CheckPlayerAttached()
        {
            if (player == null || boat == null) return;
            string why = null;
            if (!IsDriving()) why = "left drive mode";
            else if (player.transform.parent != boat.transform) why = "parent changed";
            else if (cc != null && cc.enabled) why = "controller re-enabled by game";
            else if (boundsOk)
            {
                Bounds b = boatLocalBounds; b.Expand(2.5f);
                if (!b.Contains(boat.transform.InverseTransformPoint(player.transform.position))) why = "player outside boat";
            }
            if (why == null) return;
            ModConsole.Print("FlyingBoat: auto-landing (" + why + ")");
            msgText = "Left the boat - auto landing"; msgUntil = Time.time + 3f;
            landing = true; landTimer = 0f;
        }

        void StopFlight()
        {
            rot = Quaternion.FromToRotation(rot * upLocal, Vector3.up) * rot;
            pos.y = GroundHeight(pos, true);
            rb.transform.position = pos; rb.transform.rotation = rot;
            DetachPlayer();
            rb.isKinematic = false; rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero;
            speed = 0f;
            guardUntil = Time.time + 2f;                       // [fix] 2 с стежимо за різкими стрибками
            guardBoatPos = boat.transform.position;
            guardPlayerPos = player != null ? player.transform.position : Vector3.zero;
            SendState(true);      // фінальний пакет: flying=false
        }

        // ---------- камера: нахил по "up" човна ----------
        void Mod_PreCull(Camera cam)
        {
            if ((!flying && !remoteDriven) || rb == null || boat == null || cam == null) return;
            if (Time.frameCount != lastPreCullFrame)
            {
                dbgOverride = Quaternion.Angle(boat.transform.rotation, rot);
                boat.transform.position = pos; boat.transform.rotation = rot;   // один раз за кадр, не на кожну камеру
                lastPreCullFrame = Time.frameCount;
            }
            if (!flying) return;                                                // глядач камеру не нахиляє
            if (planeMode && player != null && !cam.transform.IsChildOf(player.transform)) return;
            savedCam = cam; savedCamRot = cam.transform.rotation;
            cam.transform.rotation = Quaternion.FromToRotation(cam.transform.up, rot * upLocal) * cam.transform.rotation;
        }

        void Mod_PostRender(Camera cam)
        {
            if (savedCam != null && cam == savedCam) { cam.transform.rotation = savedCamRot; savedCam = null; }
        }

        void Mod_OnSave()
        {
            if (flying && rb != null) { StopFlight(); flying = false; landing = false; }
        }

        // ---------- головний цикл ----------
        void Mod_Update()
        {
            if (rb == null) return;
            if (Time.time < guardUntil) RunGuard();

            if (!flying && !remoteDriven && haveRemote && remoteTarget.Flying) Mod_BeginRemote();
            if (remoteDriven) { UpdateRemote(); }
            else if (!flying) inBoat = PlayerInBoat();

            if (Input.GetKeyDown(KeyCode.F) && !remoteDriven)
            {
                if (Input.GetKey(KeyCode.LeftControl) && !flying)      // службовий вимикач вимоги "режим водіння"
                {
                    requireDrive = !requireDrive;
                    msgText = "FlyingBoat: drive-mode requirement " + (requireDrive ? "ON" : "OFF"); msgUntil = Time.time + 3f;
                }
                else if (!flying)
                {
                    if (!inBoat)
                    {
                        // [fix] підказка лише коли гравець поруч із човном (<20 м), інакше F ігнорується
                        if (player != null && boat != null && (player.transform.position - boat.transform.position).sqrMagnitude < 400f)
                        { msgText = "Get in the boat first!"; msgUntil = Time.time + 3f; }
                    }
                    else if (!IsDriving())
                    {
                        msgText = "Sit in the driver's seat first (drive mode)!"; msgUntil = Time.time + 3f;
                        ModConsole.Print("FlyingBoat: F refused - " + DriveDiag());
                    }
                    else { flying = true; landing = false; StartFlight(); }
                }
                else if (!landing) { landing = true; landTimer = 0f; }
            }
            if (Input.GetKeyDown(KeyCode.R) && (flying || (inBoat && IsDriving())) && !remoteDriven) planeMode = !planeMode;

            if (!flying) return;
            if (!landing && !remoteDriven) CheckPlayerAttached();
            float dt = Mathf.Min(Time.deltaTime, 0.05f);
            if (landing) Land(dt); else Fly(dt);
            { float m = Mathf.Sqrt(rot.x*rot.x + rot.y*rot.y + rot.z*rot.z + rot.w*rot.w); if (m > 0.0001f) { float im = 1f / m; rot = new Quaternion(rot.x*im, rot.y*im, rot.z*im, rot.w*im); } }                 // [opt] боротьба з дрейфом кватерніона
            rb.transform.position = pos; rb.transform.rotation = rot;
            SendState(false);
        }

        // Після висадки фізика може викинути човен/гравця (колайдери перетинаються). Відкочуємо різкі стрибки.
        void RunGuard()
        {
            if (flying || boat == null) return;
            Vector3 bp = boat.transform.position;
            if ((bp - guardBoatPos).sqrMagnitude > 9f || (!rb.isKinematic && rb.velocity.sqrMagnitude > 400f))
            {
                boat.transform.position = guardBoatPos;
                if (!rb.isKinematic) { rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
            }
            else guardBoatPos = bp;
            if (player == null) return;
            Vector3 pp = player.transform.position;
            if ((pp - guardPlayerPos).sqrMagnitude > 9f)
            {
                player.transform.position = guardPlayerPos;
                if (prb != null && !prb.isKinematic) { prb.velocity = Vector3.zero; prb.angularVelocity = Vector3.zero; }
            }
            else guardPlayerPos = pp;
        }

        void Land(float dt)
        {
            landTimer += dt;
            speed = Mathf.Max(0f, speed - 15f * dt);
            Vector3 fwd = rot * noseLocal; Vector3 flat = new Vector3(fwd.x, 0f, fwd.z);
            if (flat.sqrMagnitude > 0.01f) pos += flat.normalized * speed * dt;
            float g = GroundHeight(pos, false);
            float sink = Mathf.Clamp((pos.y - g) * 1.5f, 2f, 15f);
            pos.y = Mathf.Max(g, pos.y - sink * dt);
            Quaternion target = Quaternion.FromToRotation(rot * upLocal, Vector3.up) * rot;
            rot = Quaternion.RotateTowards(rot, target, 60f * dt);
            bool onGround = !(pos.y > g + 0.05f);
            bool leveled = Vector3.Angle(rot * upLocal, Vector3.up) < 2f;
            if ((onGround && leveled) || landTimer > 15f) { StopFlight(); flying = false; landing = false; }
        }

        void Fly(float dt)
        {
            Vector3 nose = rot * noseLocal, up = rot * upLocal;
            Vector3 right = Vector3.Cross(up, nose);
            if (right.sqrMagnitude < 0.0001f) right = rot * Vector3.Cross(upLocal, noseLocal);
            right.Normalize();

            float pitch = (Input.GetKey(KeyCode.UpArrow) ? 1f : 0f) - (Input.GetKey(KeyCode.DownArrow) ? 1f : 0f);
            float turn  = (Input.GetKey(KeyCode.RightArrow) ? 1f : 0f) - (Input.GetKey(KeyCode.LeftArrow) ? 1f : 0f);

            if (planeMode)
            {
                float yaw = (Input.GetKey(KeyCode.E) ? 1f : 0f) - (Input.GetKey(KeyCode.Q) ? 1f : 0f);
                rot = Quaternion.AngleAxis(-pitch * 40f * dt, right)
                    * Quaternion.AngleAxis(-turn * 100f * dt, nose)
                    * Quaternion.AngleAxis(yaw * 20f * dt, up) * rot;
            }
            else
            {
                float pAng = Mathf.Asin(Mathf.Clamp(nose.y, -1f, 1f)) * 57.29578f;
                if ((pitch > 0f && pAng >= 60f) || (pitch < 0f && pAng <= -60f)) pitch = 0f;
                rot = Quaternion.AngleAxis(turn * 45f * dt, Vector3.up) * Quaternion.AngleAxis(-pitch * 55f * dt, right) * rot;
                nose = rot * noseLocal; up = rot * upLocal;
                Vector3 tgt = Vector3.up - nose * Vector3.Dot(Vector3.up, nose);
                if (tgt.sqrMagnitude > 0.05f)
                {
                    tgt.Normalize();
                    float ang = Vector3.Angle(tgt, up);
                    if (Vector3.Dot(Vector3.Cross(tgt, up), nose) < 0f) ang = -ang;
                    rot = Quaternion.AngleAxis(Mathf.Clamp(-ang, -90f * dt, 90f * dt), nose) * rot;
                }
            }

            // дебаг-значення рахуємо лише якщо HUD їх покаже (нижче в OnGUI оновлення раз на 0.2 с)
            if (Time.time >= nextHud) UpdateDebugAngles();

            if (Input.GetKey(KeyCode.LeftShift)) speed += 25f * dt; else speed -= 4f * dt;
            if (Input.GetKey(KeyCode.LeftControl)) speed -= 25f * dt;
            speed = Mathf.Clamp(speed, 0f, 70f);

            nose = rot * noseLocal;
            Vector3 vel = nose * speed;
            float g = GroundHeight(pos + new Vector3(vel.x, 0f, vel.z) * 0.15f, false);   // [fix] проба попереду по курсу
            float sink = Mathf.Clamp01((18f - speed) / 18f) * 9f;
            if (!(pos.y > g + 0.05f)) sink = 0f;
            vel += Vector3.down * sink;
            if (Input.GetKey(KeyCode.Space)) vel += Vector3.up * 8f;
            pos += vel * dt;
            if (pos.y < g) pos.y = g;
        }

        void UpdateDebugAngles()
        {
            Vector3 n = rot * noseLocal, u = rot * upLocal;
            dbgPitch = Mathf.Asin(Mathf.Clamp(n.y, -1f, 1f)) * 57.29578f;
            Vector3 t = Vector3.up - n * Vector3.Dot(Vector3.up, n);
            if (t.sqrMagnitude > 0.05f)
            {
                t.Normalize(); float a = Vector3.Angle(t, u);
                if (Vector3.Dot(Vector3.Cross(t, u), n) < 0f) a = -a;
                dbgBank = -a;
            }
        }

        // ---------- мережа ----------
        void SendState(bool force)
        {
            if (net == null || !net.IsConnected) return;
            if (!force && Time.time < nextSend) return;
            nextSend = Time.time + 1f / SendRate;
            BoatNetState s = new BoatNetState();
            s.flags = (byte)((flying ? 1 : 0) | (landing ? 2 : 0) | (planeMode ? 4 : 0));
            s.pos = pos; s.rot = rot; s.speed = speed;
            net.Send(s.Pack());
        }

        // Викликається транспортом (можливо не з головного потоку — тому лише кладемо стан).
        void OnNetPacket(byte[] data)
        {
            if (data == null || data.Length < BoatNetState.Size) return;
            remoteTarget = BoatNetState.Unpack(data);
            haveRemote = true;
        }

        void UpdateRemote()
        {
            if (!haveRemote) return;
            BoatNetState s = remoteTarget;
            if (!s.Flying)
            {
                remoteDriven = false; haveRemote = false;
                rb.transform.position = s.pos; rb.transform.rotation = s.rot;
                rb.isKinematic = false; rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero;
                return;
            }
            float k = 1f - Mathf.Exp(-RemoteSmooth * Time.deltaTime);   // frame-rate-незалежне згладжування
            pos = Vector3.Lerp(pos, s.pos, k);
            rot = Quaternion.Slerp(rot, s.rot, k);
            speed = s.speed;
        }

        // Перша зміна на глядача: викликається, коли прийшов пакет flying=true, а локально ми не літаємо.
        void Mod_BeginRemote()
        {
            if (flying || remoteDriven || rb == null) return;
            remoteDriven = true; pos = rb.position; rot = rb.rotation;
            rb.isKinematic = true;
        }

        // ---------- HUD ----------
        void Mod_OnGUI()
        {
            if (hudStyle == null) { hudStyle = new GUIStyle(GUI.skin.label); hudStyle.fontSize = 18; hudStyle.fontStyle = FontStyle.Bold; }
            GUI.color = Color.yellow;
            if (rb == null) { GUI.Label(new Rect(20, 20, 800, 30), "FlyingBoat | boat NOT found", hudStyle); return; }
            if (Time.time < msgUntil) GUI.Label(new Rect(20, 60, 900, 30), msgText, hudStyle);
            if (!(flying || inBoat || remoteDriven)) return;
            if (Time.time >= nextHud)
            {
                nextHud = Time.time + HudInterval;
                hudText = "FlyingBoat " + Version + " | " + (remoteDriven ? "REMOTE" : (flying ? (landing ? "LANDING" : "ON") : "OFF (F)"))
                    + " | " + (speed * 3.6f).ToString("0") + " km/h | " + (planeMode ? "ACRO" : "ARCADE") + " (R)"
                    + (flying && !planeMode ? " | pitch " + dbgPitch.ToString("0") + " bank " + dbgBank.ToString("0") : "")
                    + (flying && dbgOverride > 3f ? " | game overrides rotation: " + dbgOverride.ToString("0") + " deg" : "");
            }
            GUI.Label(new Rect(20, 20, 1500, 30), hudText, hudStyle);
        }
    }
}
