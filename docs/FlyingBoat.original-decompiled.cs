// Відновлено вручну з IL (FlyingBoat.dll, MSCLoader mod для My Summer Car).
// Поведінка 1:1 з оригіналом; назви локальних змінних — мої.
using System;
using MSCLoader;
using UnityEngine;

namespace FlyingBoat
{
    public class FlyingBoat : Mod
    {
        public override string ID { get { return "FlyingBoat"; } }
        public override string Name { get { return "Flying Boat"; } }
        public override string Author { get { return "you"; } }
        public override string Version { get { return "1.0"; } }
        public override string Description { get { return "F flight (only in boat) | Arrows: up/down pitch, left/right turn | Shift gas, Ctrl brake, Space climb | R: ACRO mode (barrel rolls, loops)."; } }

        GameObject boat, player; Rigidbody rb, prb; CharacterController cc;
        Vector3 pos; Quaternion rot; float speed, floorY;
        bool flying, landing, planeMode, inBoat, boundsOk, haveRef, prbWasKinematic;
        Vector3[] dirs = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
        string[] dirNames = { "+X", "-X", "+Y", "-Y", "+Z", "-Z" };
        int noseIdx = 5; Vector3 noseLocal = Vector3.back, upLocal = Vector3.up, refUp = Vector3.up;
        Transform origParent; Collider[] boatCols, playerCols; Bounds boatLocalBounds;
        float msgUntil, landTimer, dbgPitch, dbgBank, dbgOverride; string msgText = ""; int lastOvrFrame = -1;
        Camera savedCam; Quaternion savedCamRot;

        public override void ModSetup()
        {
            SetupFunction(Setup.OnLoad, new Action(Mod_OnLoad));
            SetupFunction(Setup.Update, new Action(Mod_Update));
            SetupFunction(Setup.OnSave, new Action(Mod_OnSave));
            SetupFunction(Setup.OnGUI,  new Action(Mod_OnGUI));
        }

        void Mod_OnLoad()
        {
            flying = false; landing = false; boundsOk = false; speed = 0f;
            Camera.onPreCull    = (Camera.CameraCallback)Delegate.Remove(Camera.onPreCull,    new Camera.CameraCallback(Mod_PreCull));
            Camera.onPostRender = (Camera.CameraCallback)Delegate.Remove(Camera.onPostRender, new Camera.CameraCallback(Mod_PostRender));
            Camera.onPreCull    = (Camera.CameraCallback)Delegate.Combine(Camera.onPreCull,    new Camera.CameraCallback(Mod_PreCull));
            Camera.onPostRender = (Camera.CameraCallback)Delegate.Combine(Camera.onPostRender, new Camera.CameraCallback(Mod_PostRender));
            boat = GameObject.Find("BOAT");
            if (boat != null)
            {
                rb = boat.GetComponent<Rigidbody>();
                player = GameObject.Find("PLAYER");
                if (player == null) ModConsole.Print("FlyingBoat 1.0: couldn't find PLAYER.");
                if (rb == null) ModConsole.Print("FlyingBoat 1.0: couldn't find the boat's Rigidbody.");
                else ModConsole.Print("FlyingBoat 1.0 loaded, boat found.");
            }
        }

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
            if (boundsOk) ModConsole.Print("FlyingBoat: boat bounds size = " + boatLocalBounds.size);
        }

        bool PlayerInBoat()
        {
            if (player == null || boat == null) return false;
            if (!boundsOk) ComputeBounds();
            if (!boundsOk) return Vector3.Distance(player.transform.position, boat.transform.position) < 3f;
            Vector3 lp = boat.transform.InverseTransformPoint(player.transform.position);
            Bounds b = boatLocalBounds; b.Expand(0.6f);
            return b.Contains(lp);
        }

        void SetIgnore(bool ignore)
        {
            if (boatCols == null || playerCols == null) return;
            for (int i = 0; i < boatCols.Length; i++)
            {
                if (boatCols[i] == null) continue;
                for (int j = 0; j < playerCols.Length; j++)
                {
                    if (playerCols[j] == null) continue;
                    Physics.IgnoreCollision(boatCols[i], playerCols[j], ignore);
                }
            }
        }

        void StartFlight()
        {
            pos = rb.position; rot = rb.rotation; floorY = pos.y;
            Vector3 up = (Quaternion.Inverse(rot) * Vector3.up).normalized;
            if (!haveRef) { refUp = up; haveRef = true; ModConsole.Print("FlyingBoat: calibrated, up(local) = " + up); }
            else if (Vector3.Angle(up, refUp) > 12f)
            {
                ModConsole.Print("FlyingBoat: boat is tilted, using the saved calibration");
                msgText = "Boat is tilted - using saved calibration"; msgUntil = Time.time + 3f;
            }
            upLocal = refUp; ComputeNose();
            ModConsole.Print("FlyingBoat: up(local) = " + upLocal + ", nose = " + dirNames[noseIdx]);
            speed = Mathf.Max(0f, Vector3.Dot(rb.velocity, rot * noseLocal));
            rb.isKinematic = true;
            if (player != null)
            {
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
        }

        void StopFlight()
        {
            rot = Quaternion.FromToRotation(rot * upLocal, Vector3.up) * rot;
            pos.y = GroundHeight(pos);
            rb.transform.position = pos; rb.transform.rotation = rot;
            if (player != null)
            {
                player.transform.parent = origParent;
                if (prb != null)
                {
                    prb.isKinematic = prbWasKinematic;
                    if (!prbWasKinematic) { prb.velocity = Vector3.zero; prb.angularVelocity = Vector3.zero; }
                }
                if (cc != null) cc.enabled = true;
                SetIgnore(false);
            }
            rb.isKinematic = false; rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero;
            speed = 0f;
        }

        void Mod_PreCull(Camera cam)
        {
            try
            {
                if (!flying || rb == null || boat == null || cam == null) return;
                if (Time.frameCount != lastOvrFrame)
                {
                    dbgOverride = Quaternion.Angle(boat.transform.rotation, rot);
                    lastOvrFrame = Time.frameCount;
                }
                boat.transform.position = pos; boat.transform.rotation = rot;
                if (planeMode && player != null && !cam.transform.IsChildOf(player.transform)) return; // sic: оригінальна умова
                Vector3 worldUp = rot * upLocal;
                savedCam = cam; savedCamRot = cam.transform.rotation;
                cam.transform.rotation = Quaternion.FromToRotation(cam.transform.up, worldUp) * cam.transform.rotation;
            }
            catch { }
        }

        void Mod_PostRender(Camera cam)
        {
            try { if (savedCam != null && cam == savedCam) { cam.transform.rotation = savedCamRot; savedCam = null; } }
            catch { }
        }

        void Mod_OnSave() { if (flying && rb != null) { StopFlight(); flying = false; landing = false; } }

        void Mod_Update()
        {
            if (rb == null) return;
            if (!flying) inBoat = PlayerInBoat();
            if (Input.GetKeyDown(KeyCode.F))
            {
                if (!flying)
                {
                    if (!inBoat) { msgText = "Get in the boat first!"; msgUntil = Time.time + 3f; ModConsole.Print("FlyingBoat: get in the boat first."); }
                    else { flying = true; landing = false; StartFlight(); }
                }
                else if (!landing) { landing = true; landTimer = 0f; }
            }
            if (Input.GetKeyDown(KeyCode.R) && (flying || inBoat)) planeMode = !planeMode;
            if (!flying) return;
            float dt = Mathf.Min(Time.deltaTime, 0.05f);
            if (landing) Land(dt); else Fly(dt);
        }

        float GroundHeight(Vector3 p)
        {
            float g = floorY;
            RaycastHit[] hits = Physics.RaycastAll(new Vector3(p.x, p.y + 60f, p.z), Vector3.down, 3000f);
            float best = float.MaxValue, bestY = -99999f; bool found = false;
            for (int i = 0; i < hits.Length; i++)
            {
                Collider c = hits[i].collider;
                if (c == null || c.isTrigger) continue;
                if (c.transform.IsChildOf(boat.transform)) continue;
                if (!(c is TerrainCollider))
                {
                    Vector3 s = c.bounds.size;
                    if (s.x * s.z < 6f) continue;
                }
                if (hits[i].distance < best) { best = hits[i].distance; bestY = hits[i].point.y; found = true; }
            }
            if (found) g = Mathf.Max(floorY, bestY + 0.3f);
            return g;
        }

        void Land(float dt)
        {
            landTimer += dt;
            speed = Mathf.Max(0f, speed - 15f * dt);
            Vector3 fwd = rot * noseLocal; Vector3 flat = new Vector3(fwd.x, 0f, fwd.z);
            if (flat.sqrMagnitude > 0.01f) pos += flat.normalized * speed * dt;
            float g = GroundHeight(pos);
            float sink = Mathf.Clamp((pos.y - g) * 1.5f, 2f, 15f);
            pos.y = Mathf.Max(g, pos.y - sink * dt);
            Quaternion target = Quaternion.FromToRotation(rot * upLocal, Vector3.up) * rot;
            rot = Quaternion.RotateTowards(rot, target, 60f * dt);
            rb.transform.position = pos; rb.transform.rotation = rot;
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
                float roll = turn;
                float yaw = (Input.GetKey(KeyCode.E) ? 1f : 0f) - (Input.GetKey(KeyCode.Q) ? 1f : 0f);
                Quaternion qp = Quaternion.AngleAxis(-pitch * 40f * dt, right);
                Quaternion qr = Quaternion.AngleAxis(-roll * 100f * dt, nose);
                Quaternion qy = Quaternion.AngleAxis(yaw * 20f * dt, up);
                rot = qp * qr * qy * rot;
            }
            else
            {
                float pAng = Mathf.Asin(Mathf.Clamp(nose.y, -1f, 1f)) * 57.29578f;
                if (!(pitch <= 0f || pAng < 60f)) pitch = 0f;
                if (!(pitch >= 0f || pAng > -60f)) pitch = 0f;
                Quaternion qp = Quaternion.AngleAxis(-pitch * 55f * dt, right);
                Quaternion qy = Quaternion.AngleAxis(turn * 45f * dt, Vector3.up);
                rot = qy * qp * rot;
                nose = rot * noseLocal; up = rot * upLocal;
                Vector3 tgt = Vector3.up - nose * Vector3.Dot(Vector3.up, nose);
                if (tgt.sqrMagnitude > 0.05f)
                {
                    tgt.Normalize();
                    float ang = Vector3.Angle(tgt, up);
                    if (Vector3.Dot(Vector3.Cross(tgt, up), nose) < 0f) ang = -ang;
                    float fix = Mathf.Clamp(0f - ang, -90f * dt, 90f * dt);
                    rot = Quaternion.AngleAxis(fix, nose) * rot;
                }
            }
            Vector3 n2 = rot * noseLocal, u2 = rot * upLocal;
            dbgPitch = Mathf.Asin(Mathf.Clamp(n2.y, -1f, 1f)) * 57.29578f;
            Vector3 t2 = Vector3.up - n2 * Vector3.Dot(Vector3.up, n2);
            if (t2.sqrMagnitude > 0.05f)
            {
                t2.Normalize(); float a = Vector3.Angle(t2, u2);
                if (Vector3.Dot(Vector3.Cross(t2, u2), n2) < 0f) a = -a;
                dbgBank = -a;
            }
            if (Input.GetKey(KeyCode.LeftShift)) speed += 25f * dt; else speed -= 4f * dt;
            if (Input.GetKey(KeyCode.LeftControl)) speed -= 25f * dt;
            speed = Mathf.Clamp(speed, 0f, 70f);
            nose = rot * noseLocal;
            Vector3 vel = nose * speed;
            float sink = Mathf.Clamp01((18f - speed) / 18f) * 9f;
            float g = GroundHeight(pos);
            if (!(pos.y > g + 0.05f)) sink = 0f;
            vel += Vector3.down * sink;
            if (Input.GetKey(KeyCode.Space)) vel += Vector3.up * 8f;
            pos += vel * dt;
            float g2 = GroundHeight(pos);
            if (pos.y < g2) pos.y = g2;
            rb.transform.position = pos; rb.transform.rotation = rot;
        }

        void Mod_OnGUI()
        {
            GUI.color = Color.yellow;
            GUIStyle st = new GUIStyle(GUI.skin.label); st.fontSize = 18; st.fontStyle = FontStyle.Bold;
            if (rb == null) { GUI.Label(new Rect(20, 20, 800, 30), "FlyingBoat 1.0 | boat NOT found", st); return; }
            if (Time.time < msgUntil) GUI.Label(new Rect(20, 60, 900, 30), msgText, st);
            if (flying || inBoat)
                GUI.Label(new Rect(20, 20, 1500, 30),
                    "FlyingBoat 1.0 | " + (flying ? (landing ? "LANDING" : "ON") : "OFF (F)") + " | " + (speed * 3.6f).ToString("0") + " km/h | " +
                    (planeMode ? "ACRO" : "ARCADE") + " (R)" +
                    (flying && !planeMode ? " | pitch " + dbgPitch.ToString("0") + " bank " + dbgBank.ToString("0") : "") +
                    (flying && dbgOverride > 3f ? " | game overrides rotation: " + dbgOverride.ToString("0") + " deg" : ""), st);
        }
    }
}
