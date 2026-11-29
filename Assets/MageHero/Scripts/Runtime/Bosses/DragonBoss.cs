using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace MageHero
{
    /// Jefes dragón construidos con DragonKit (mallas low poly facetadas con escamas):
    ///  - Nivel 2 Desierto · AZHAR: dragón de una cabeza que CAMINA sobre 4 patas (alas recogidas en el lomo).
    ///    Lanza abanicos de fuego a media distancia y barre con la maza de la cola si el mago se acerca.
    ///    Habilidades (cada 8–10 s): se acerca y da un coletazo largo; ventisca de arena que ralentiza; y en la
    ///    fase 2 (mitad de vida) también embiste y alza el vuelo en círculo dejando un anillo de fuego y lanzando
    ///    una bola de fuego gigante, para volver a aterrizar en su sitio.
    ///  - Nivel 3 Costa Chatarra · HIDRAKHAN: dragón de varias cabezas (hielo y fuego). Cada cabeza apunta y ataca
    ///    por su cuenta (bolas de fuego / esquirlas de hielo); con poca vida atacan todas a la vez.
    ///    Habilidades: pilar de hielo vertical (congela), columna de fuego que dura 3,5 s y, en la fase 2,
    ///    lluvia de meteoritos en un área pequeña. Nunca encadena un ataque fuerte mientras el mago está congelado.
    /// Animación procedural: paso cruzado con rodillas que se doblan y cuerpo que se mece (en tierra) o aleteo con
    /// bajada rápida (en vuelo), respiración, cuellos que se balancean, mandíbulas, cola ondulante y rugido con la
    /// cabeza al cielo. La piel destella al recibir un golpe.
    [RequireComponent(typeof(HealthSystem))]
    public class DragonBoss : MonoBehaviour
    {
        public float fireballDamage = 14f, iceDamage = 9f, cooldown = 3.2f, fireballSpeed = 14f, iceSpeed = 19f;
        public int fireballsPerVolley = 3, shardsPerVolley = 5;
        public float spreadDegrees = 10f;
        public float minRange = 5f, maxRange = 26f, keepAway = 6f;
        public bool canFly = true;        // false = camina siempre sobre sus 4 patas (Azhar)
        public bool landsInPhase2;        // vuela y aterriza a mitad de vida
        public bool chargesInPhase2;      // a mitad de vida se enfurece y empieza a embestir (Azhar)
        public bool headsTogetherLowHp;   // Hidrakhan
        public enum Skills { None, Azhar, Hidrakhan }
        public Skills skills = Skills.None;
        public Vector2 abilityInterval = new Vector2(8f, 10f);
        public float gustDamage = 6f, giantFireballDamage = 24f, ringFireDamage = 5f;
        public float pillarIceDamage = 12f, pillarFireDamage = 5f, meteorDamage = 12f;
        public float tailDamage = 20f, rushDamage = 22f;
        public float roarPitch = 1f;
        public const float HoverHeight = 2.4f;

        class HeadState
        {
            public DragonHeadRig rig;
            public float chargeT = -1f, nextShot;
            public int shotsLeft;
            public GameObject glow;
            public float castUntil;            // cargando una habilidad (boca abierta y brillo)
            public bool Casting => Time.time < castUntil;
            public bool Busy => chargeT >= 0f || shotsLeft > 0 || Casting;
        }

        DragonRig rig;
        readonly List<HeadState> heads = new List<HeadState>();
        FinalBoss boss; EnemyAI3D ai; HealthSystem hs; Transform player; CapsuleCollider col;
        float size = 1f, groundHeight;
        float nextFire, nextSwipe, nextAbility, flash, flapPhase, stepPhase, swipeYaw, crouch, spreadUntil, roarUntil;
        float flyHeight = HoverHeight;
        int nextHead;
        string lastAbility = "";
        bool flying = true, busy, roared, phase2;
        Vector3 lastPos;
        int groundMask, obstacleMask;

        // ------------------------------------------------------------------ construcción
        public static DragonBoss Build(GameObject root, DragonSpec spec)
        {
            var d = root.AddComponent<DragonBoss>();
            d.rig = DragonKit.Build(root.transform, spec, HoverHeight);
            d.size = spec.size;
            d.groundHeight = d.rig.legLength * spec.size;
            foreach (var h in d.rig.heads) d.heads.Add(new HeadState { rig = h });
            return d;
        }

        // ------------------------------------------------------------------ comportamiento
        void Start()
        {
            boss = GetComponent<FinalBoss>(); ai = GetComponent<EnemyAI3D>(); hs = GetComponent<HealthSystem>(); col = GetComponent<CapsuleCollider>();
            var p = GameObject.FindWithTag("Player"); if (p != null) player = p.transform;
            flying = canFly;
            if (ai != null)
            {
                ai.meleeEnabled = false; ai.attackRange = canFly ? 11f : 7.5f * size;
                ai.bodyRadius = 1.05f * size; ai.probeHeight = 1.2f;       // esquiva rocas a la medida de su cuerpo
            }
            if (!canFly)
            {
                keepAway = 0f;
                var mp = rig.model.localPosition; mp.y = groundHeight; rig.model.localPosition = mp;
            }
            groundMask = GameLayers.Exists(GameLayers.Environment) ? GameLayers.Mask(GameLayers.Environment) : Physics.DefaultRaycastLayers;
            obstacleMask = GameLayers.Exists(GameLayers.Obstacles) ? GameLayers.Mask(GameLayers.Obstacles) : 0;
            nextFire = Time.time + 2.5f;
            nextAbility = Time.time + 6f;
            lastPos = transform.position;
            flapPhase = Random.value * 6f;
            hs.Damaged += (_, __) => flash = 1f;
            hs.Died += _ => OnDied();
        }

        void Update()
        {
            if (hs.IsDead || rig == null) return;
            UpdateFlash();
            Animate();
            if (boss == null || !boss.IsAwake || player == null) return;
            if (!roared)
            {
                roared = true;
                MageAudio.PlayBossRoar(transform.position, roarPitch);
                roarUntil = Time.time + 1.4f; spreadUntil = Time.time + 1.8f;   // ruge con las alas abiertas
            }

            foreach (var h in heads) UpdateHead(h);
            if (busy) return;

            Vector3 to = player.position - transform.position; to.y = 0f;
            float dist = to.magnitude;

            if (landsInPhase2 && !phase2 && hs.Normalized < 0.5f && !AnyHeadBusy()) { StartCoroutine(Land()); return; }
            if (chargesInPhase2 && !phase2 && hs.Normalized < 0.5f && !AnyHeadBusy()) { StartCoroutine(Enrage()); return; }
            // Sin combos injustos: mientras el mago está congelado no empieza ataques nuevos.
            bool playerFrozen = PlayerStatus.Frozen || BossCalm.Active;   // también en la tregua tras revivir
            if (playerFrozen) nextFire = Mathf.Max(nextFire, Time.time + 0.6f);
            if (!playerFrozen && Time.time >= nextAbility && !AnyHeadBusy() && dist <= maxRange && StartAbility(dist)) return;
            if (!playerFrozen && !flying && dist < 4.6f * size && Time.time >= nextSwipe && !AnyHeadBusy()) { StartCoroutine(TailSwipe()); return; }
            if (flying && keepAway > 0f && dist < keepAway) Retreat(-to.normalized);

            if (!playerFrozen && Time.time >= nextFire && !AnyHeadBusy() && dist >= minRange * (flying ? 1f : 0.4f) && dist <= maxRange)
            {
                bool together = headsTogetherLowHp && heads.Count > 1 && hs.Normalized < 0.35f;
                if (together) { foreach (var h in heads) TryCharge(h); }
                else TryCharge(heads[nextHead++ % heads.Count]);
                nextFire = Time.time + cooldown * Random.Range(0.85f, 1.15f) * (together ? 1.2f : 1f);
            }
        }

        bool AnyHeadBusy() { foreach (var h in heads) if (h.Busy) return true; return false; }

        void TryCharge(HeadState h)
        {
            if (!BossKit.LineOfSight(h.rig.mouth.position, player.position + Vector3.up)) return;
            h.chargeT = 0f;
            var spec = h.rig.spec;
            h.glow = RuntimeMaterials.Prim(PrimitiveType.Sphere, spec.ice ? "HieloEnBoca" : "FuegoEnBoca", null, h.rig.mouth.position, Vector3.one * 0.1f, RuntimeMaterials.Glow(spec.breathCore), false);
            var l = h.glow.AddComponent<Light>(); l.type = LightType.Point; l.color = spec.breathGlow; l.range = 4.5f; l.intensity = 3f; l.shadows = LightShadows.None;
        }

        void UpdateHead(HeadState h)
        {
            var spec = h.rig.spec;
            if (h.glow != null && h.chargeT < 0f && h.shotsLeft <= 0)
            {
                if (h.Casting)
                {
                    float k = 1f - Mathf.Clamp01((h.castUntil - Time.time) / 0.6f);
                    h.glow.transform.position = h.rig.mouth.position;
                    h.glow.transform.localScale = Vector3.one * Mathf.Lerp(0.1f, 0.7f, k);
                    FacePlayer(4f);
                }
                else { Destroy(h.glow); h.glow = null; }
                return;
            }
            if (h.chargeT >= 0f)
            {
                h.chargeT += Time.deltaTime;
                FacePlayer(5f);
                float k = Mathf.Clamp01(h.chargeT / 0.7f);
                if (h.glow != null) { h.glow.transform.position = h.rig.mouth.position; h.glow.transform.localScale = Vector3.one * Mathf.Lerp(0.1f, 0.65f, k); }
                if (h.chargeT >= 0.7f) { h.chargeT = -1f; h.shotsLeft = spec.ice ? shardsPerVolley : fireballsPerVolley; h.nextShot = Time.time; }
                return;
            }
            if (h.shotsLeft <= 0 || Time.time < h.nextShot) return;

            int total = spec.ice ? shardsPerVolley : fireballsPerVolley;
            int i = total - h.shotsLeft;
            float spread = spec.ice ? spreadDegrees * 1.8f : spreadDegrees;
            float angle = total == 1 ? 0f : Mathf.Lerp(-spread, spread, i / (float)(total - 1));
            Vector3 from = h.rig.mouth.position;
            float speed = spec.ice ? iceSpeed : fireballSpeed;
            float t = Vector3.Distance(from, player.position) / speed;
            Vector3 target = BossKit.Predict(player, t * 0.6f) + Vector3.up * 0.9f;
            Vector3 dir = Quaternion.AngleAxis(angle, Vector3.up) * (target - from).normalized;
            BossKit.Fireball(from, dir, speed, spec.ice ? iceDamage : fireballDamage, spec.breathCore, spec.breathGlow, spec.ice ? 0.42f : 0.7f);
            HitFX.Spark(from, spec.breathGlow, 0.6f);
            h.shotsLeft--;
            h.nextShot = Time.time + (spec.ice ? 0.08f : 0.14f);
            if (h.shotsLeft <= 0 && h.glow != null) Destroy(h.glow);
        }

        IEnumerator Land()
        {
            busy = true; phase2 = true;
            MageAudio.PlayBossRoar(transform.position, roarPitch * 0.9f);
            UIManager.Instance?.ShowMessage($"¡{(boss != null ? boss.bossName : "El dragón")} aterriza!  Cuidado con su cola", 2.5f);
            flying = false;
            yield return new WaitForSeconds(1.2f);
            CameraShake3D.Shake(0.35f, 0.6f);
            Dust(transform.position, 46, 3.2f);
            if (ai != null) ai.attackRange = 3.4f * size;
            keepAway = 0f; cooldown *= 1.3f;
            nextSwipe = Time.time + 1.5f;
            busy = false;
        }

        /// Fase 2 de Azhar: ruge con las alas abiertas, sacude la cámara y se vuelve más rápido.
        IEnumerator Enrage()
        {
            busy = true; phase2 = true;
            MageAudio.PlayBossRoar(transform.position, roarPitch * 0.85f);
            UIManager.Instance?.ShowMessage($"¡{(boss != null ? boss.bossName : "El dragón")} se enfurece!  Cuidado con sus embestidas", 2.5f);
            CameraShake3D.Shake(0.3f, 0.8f);
            roarUntil = Time.time + 1.5f; spreadUntil = Time.time + 1.9f;
            yield return new WaitForSeconds(1.6f);
            yield return StartCoroutine(EnragedFlightChase());
            if (ai != null) ai.moveSpeed *= 1.25f;
            cooldown *= 0.9f;
            nextAbility = Time.time + 1.5f;
            busy = false;
        }

        [Header("Furia: persecución en vuelo (Azhar)")]
        public float furyFlightHeight = 7.5f;    // altura del vuelo (más alto que el vuelo en círculo)
        public float furyChaseSeconds = 9f;      // cuánto dura la persecución
        public float furyChaseSpeed = 5.2f;      // m/s (el mago corre a ~4.2: hay que esquivar, no basta con huir)
        public float furyBurstInterval = 1.3f;   // segundos entre ráfagas
        public float furyBurstDamage = 10f;

        /// Al enfurecerse: despega muy alto, persigue al mago volando y le suelta ráfagas de fuego desde el aire.
        /// Cada ráfaga son 3 bolas en parábola con marca roja en el suelo (se pueden esquivar) que dejan fuego unos
        /// segundos. Al terminar aterriza donde esté y sigue la pelea en tierra.
        IEnumerator EnragedFlightChase()
        {
            bool aiWas = ai != null && ai.enabled;
            if (ai != null) ai.enabled = false;
            string name = boss != null ? boss.bossName : "El dragón";

            // Despegue
            for (float t = 0f; t < 0.6f; t += Time.deltaTime) { crouch = Mathf.Clamp01(t / 0.4f); yield return null; }
            crouch = 0f;
            Dust(transform.position, 50, 4f);
            CameraShake3D.Shake(0.25f, 0.5f);
            flyHeight = furyFlightHeight; flying = true;
            UIManager.Instance?.ShowMessage($"¡{name} te persigue desde el cielo!  Esquiva las marcas de fuego", 3f);
            yield return new WaitForSeconds(1.1f);

            // Persecución
            float nextBurst = Time.time + 0.5f;
            for (float t = 0f; t < furyChaseSeconds && player != null && !hs.IsDead; t += Time.deltaTime)
            {
                Vector3 to = player.position - transform.position; to.y = 0f;
                float dist = to.magnitude;
                // Se queda un poco detrás del mago (no encima) para que se le vea venir.
                Vector3 goal = player.position - (dist > 0.01f ? to / dist : transform.forward) * 4f;
                // No sale de su territorio: si el mago huye lejos, lo espera volando en el borde.
                if (ai != null && boss != null)
                {
                    Vector3 off = goal - ai.Home; off.y = 0f;
                    if (off.magnitude > boss.territoryRadius) goal = ai.Home + off.normalized * boss.territoryRadius;
                }
                Vector3 step = goal - transform.position; step.y = 0f;
                if (step.magnitude > 0.2f)
                {
                    Vector3 next = transform.position + Vector3.ClampMagnitude(step, furyChaseSpeed * Time.deltaTime);
                    if (Physics.Raycast(next + Vector3.up * 20f, Vector3.down, out RaycastHit g, 40f, groundMask, QueryTriggerInteraction.Ignore))
                    {
                        next.y = Mathf.Lerp(transform.position.y, g.point.y, Time.deltaTime * 6f);
                        transform.position = next;           // sin suelo debajo (fuera del mapa) no avanza
                    }
                }
                FacePlayer(5f);

                if (Time.time >= nextBurst && !PlayerStatus.Frozen)
                {
                    nextBurst = Time.time + furyBurstInterval;
                    StartCoroutine(FireBurstFromSky());
                }
                yield return null;
            }

            // Aterrizaje donde esté
            flying = false; flyHeight = HoverHeight;
            yield return new WaitForSeconds(0.9f);
            CameraShake3D.Shake(0.35f, 0.5f);
            Dust(transform.position, 46, 3.2f);
            if (ai != null) ai.enabled = aiWas;
        }

        /// Ráfaga desde el aire: carga fuego en la boca y lanza 3 bolas en abanico hacia donde va el mago.
        IEnumerator FireBurstFromSky()
        {
            var h = heads[0];
            var spec = h.rig.spec;
            Cast(h, spec.breathCore, spec.breathGlow, 0.35f);
            roarUntil = Time.time + 0.3f;
            yield return new WaitForSeconds(0.35f);
            if (player == null || hs.IsDead) yield break;

            Vector3 from = h.rig.mouth.position;
            Vector3 aim = BossKit.Predict(player, 0.7f);
            Vector3 side = Vector3.Cross(Vector3.up, aim - transform.position); side.y = 0f;
            side = side.sqrMagnitude > 0.01f ? side.normalized : transform.right;
            foreach (float o in new[] { -2f, 0f, 2f })
            {
                Vector3 target = GroundPoint(aim + side * o);
                var ball = RuntimeMaterials.Prim(PrimitiveType.Sphere, "RafagaFuego", null, from, Vector3.one * 0.75f, RuntimeMaterials.Glow(spec.breathCore), false);
                RuntimeMaterials.Prim(PrimitiveType.Sphere, "Halo", ball.transform, Vector3.zero, Vector3.one * 1.5f, RuntimeMaterials.GlowTransparent(new Color(spec.breathGlow.r, spec.breathGlow.g, spec.breathGlow.b, 0.35f)), false);
                var trail = ball.AddComponent<TrailRenderer>();
                trail.time = 0.3f; trail.startWidth = 0.8f; trail.endWidth = 0f;
                trail.sharedMaterial = RuntimeMaterials.Glow(spec.breathGlow); trail.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                var arc = ArcProjectile.Launch(ball, from, target, 0.85f, 0.6f, furyBurstDamage, 1.6f, spec.breathGlow);
                arc.Landed += p => DragonHazards.FirePatch(p, 1.1f, 2.5f, ringFireDamage);
            }
            HitFX.Spark(from, spec.breathGlow, 0.8f);
        }

        /// Embestida: agacha la cabeza y escarba (aviso), luego corre en línea recta hacia donde estaba el mago.
        /// Se detiene al chocar con un obstáculo o al salir del terreno.
        IEnumerator Rush()
        {
            busy = true;
            bool aiWas = ai != null && ai.enabled;
            if (ai != null) ai.enabled = false;
            for (float t = 0f; t < 0.7f; t += Time.deltaTime)
            {
                FacePlayer(6f);
                crouch = Mathf.Clamp01(t / 0.5f);
                yield return null;
            }
            Vector3 dir = player != null ? player.position - transform.position : transform.forward;
            dir.y = 0f; dir.Normalize();
            bool hit = false;
            float travelled = 0f;
            int frame = 0;
            while (travelled < 16f && player != null && !hs.IsDead)
            {
                float stepLen = 12f * Time.deltaTime;
                if (obstacleMask != 0 && Physics.SphereCast(transform.position + Vector3.up * 1.5f, 1f, dir, out _, 1.6f * size, obstacleMask, QueryTriggerInteraction.Ignore)) break;
                Vector3 next = transform.position + dir * stepLen;
                if (!Physics.Raycast(next + Vector3.up * 3f, Vector3.down, out RaycastHit g, 8f, groundMask, QueryTriggerInteraction.Ignore)) break;
                next.y = g.point.y;
                transform.position = next;
                travelled += stepLen;
                if (!hit)
                {
                    Vector3 d = player.position - transform.position; d.y = 0f;
                    if (d.magnitude < 2.6f * size)
                    {
                        hit = true;
                        var phs = player.GetComponent<HealthSystem>();
                        if (phs != null && phs.TakeDamage(rushDamage)) CameraShake3D.Shake(0.35f, 0.4f);
                    }
                }
                if (++frame % 6 == 0) Dust(transform.position, 4, 1.2f);
                yield return null;
            }
            Dust(transform.position, 16, 2f);
            for (float t = 0f; t < 0.3f; t += Time.deltaTime) { crouch = 1f - t / 0.3f; yield return null; }
            crouch = 0f;
            if (ai != null) ai.enabled = aiWas;
            busy = false;
        }

        IEnumerator TailSwipe()
        {
            busy = true;
            nextSwipe = Time.time + 4.5f;
            // Amago: se agacha y gira un poco hacia el lado contrario
            for (float t = 0f; t < 0.35f; t += Time.deltaTime) { swipeYaw = Mathf.Lerp(0f, -25f, t / 0.35f); yield return null; }
            bool hit = false;
            const float dur = 0.75f;
            for (float t = 0f; t < dur; t += Time.deltaTime)
            {
                float k = t / dur;
                swipeYaw = Mathf.Lerp(-25f, 360f, k * k * (3f - 2f * k));
                if (!hit && k > 0.4f && player != null)
                {
                    hit = true;
                    Vector3 d = player.position - transform.position; d.y = 0f;
                    if (d.magnitude < 5.6f * size)
                    {
                        var phs = player.GetComponent<HealthSystem>();
                        if (phs != null && phs.TakeDamage(tailDamage)) CameraShake3D.Shake(0.25f, 0.35f);
                    }
                    Dust(transform.position, 20, 2.2f);
                }
                yield return null;
            }
            swipeYaw = 0f;
            busy = false;
        }

        // ------------------------------------------------------------------ habilidades especiales
        /// Elige una habilidad que no sea la misma que la anterior. Las más fuertes solo aparecen en la fase 2.
        bool StartAbility(float dist)
        {
            var pool = new List<string>();
            if (skills == Skills.Azhar)
            {
                if (!flying) pool.Add("cola");
                if (dist < 15f) pool.Add("ventisca");
                if (phase2) { pool.Add("vuelo"); if (dist > 6f * size && dist < 18f) pool.Add("embestida"); }
            }
            else if (skills == Skills.Hidrakhan)
            {
                pool.Add("hielo"); pool.Add("fuego");
                if (phase2) pool.Add("meteoros");
            }
            if (pool.Count == 0) return false;
            if (pool.Count > 1) pool.Remove(lastAbility);
            string a = pool[Random.Range(0, pool.Count)];
            lastAbility = a;
            nextAbility = Time.time + Random.Range(abilityInterval.x, abilityInterval.y);
            nextFire = Mathf.Max(nextFire, Time.time + 2f);        // no escupe fuego encima de la habilidad
            switch (a)
            {
                case "cola": StartCoroutine(TailApproach()); break;
                case "ventisca": StartCoroutine(SandStorm()); break;
                case "vuelo": StartCoroutine(FlightCircle()); break;
                case "embestida": StartCoroutine(Rush()); break;
                case "hielo": StartCoroutine(PillarAttack(true)); break;
                case "fuego": StartCoroutine(PillarAttack(false)); break;
                case "meteoros": StartCoroutine(MeteorShower()); break;
            }
            return true;
        }

        /// La cabeza abre la boca y se le enciende un brillo durante 'seconds' (aviso de la habilidad).
        void Cast(HeadState h, Color core, Color glowColor, float seconds)
        {
            if (h.glow != null) Destroy(h.glow);
            h.castUntil = Time.time + seconds;
            h.glow = RuntimeMaterials.Prim(PrimitiveType.Sphere, "Carga", null, h.rig.mouth.position, Vector3.one * 0.1f, RuntimeMaterials.Glow(core), false);
            var l = h.glow.AddComponent<Light>(); l.type = LightType.Point; l.color = glowColor; l.range = 5f; l.intensity = 3.5f; l.shadows = LightShadows.None;
        }

        HeadState HeadFor(bool ice)
        {
            foreach (var h in heads) if (h.rig.spec.ice == ice) return h;
            return heads[0];
        }

        Vector3 GroundPoint(Vector3 p)
        {
            return RuntimeMaterials.Ground(p, out Vector3 g) ? g : p;
        }

        /// AZHAR · Se acerca rápido al mago y barre con su larga cola.
        IEnumerator TailApproach()
        {
            busy = true;
            bool aiWas = ai != null && ai.enabled;
            if (ai != null) ai.enabled = false;
            MageAudio.PlayBossRoar(transform.position, roarPitch * 1.15f);
            for (float t = 0f; t < 2.4f && player != null && !hs.IsDead; t += Time.deltaTime)
            {
                Vector3 to = player.position - transform.position; to.y = 0f;
                if (to.magnitude < 3.6f * size) break;
                FacePlayer(7f);
                Vector3 dir = to.normalized;
                if (obstacleMask != 0 && Physics.SphereCast(transform.position + Vector3.up * 1.2f, 0.9f * size, dir, out _, 1.4f * size, obstacleMask, QueryTriggerInteraction.Ignore)) break;
                Vector3 next = transform.position + dir * 5f * Time.deltaTime;
                if (!Physics.Raycast(next + Vector3.up * 3f, Vector3.down, out RaycastHit g, 8f, groundMask, QueryTriggerInteraction.Ignore) || g.normal.y < 0.6f) break;
                next.y = g.point.y;
                transform.position = next;
                yield return null;
            }
            if (ai != null) ai.enabled = aiWas;
            nextSwipe = 0f;
            yield return StartCoroutine(TailSwipe());
        }

        /// AZHAR · Ventisca de arena: carga aire, ruge y suelta un cono de arena que ralentiza al mago 3 s.
        IEnumerator SandStorm()
        {
            busy = true;
            var h = heads[0];
            Cast(h, new Color(1f, 0.85f, 0.55f), new Color(1f, 0.75f, 0.4f), 0.7f);
            for (float t = 0f; t < 0.7f; t += Time.deltaTime) { FacePlayer(6f); crouch = 0.4f * t / 0.7f; yield return null; }
            crouch = 0f;
            roarUntil = Time.time + 0.9f;
            MageAudio.PlayBossRoar(transform.position, roarPitch * 1.3f);
            Vector3 dir = player != null ? player.position - transform.position : transform.forward;
            Vector3 from = transform.position + transform.forward * 2.2f * size + Vector3.up * 0.2f;
            DragonHazards.SandGust(from, dir, 16f, gustDamage, 0.55f, 3f);
            Dust(from, 30, 3f);
            yield return new WaitForSeconds(0.6f);
            busy = false;
        }

        /// AZHAR (fase 2) · Abre las alas y despega, da una vuelta en círculo alrededor del mago dejando un anillo
        /// de fuego en el suelo (con huecos para escapar o saltar), le lanza una bola de fuego gigante desde el aire
        /// y aterriza en el mismo sitio de donde salió.
        IEnumerator FlightCircle()
        {
            busy = true;
            bool aiWas = ai != null && ai.enabled;
            if (ai != null) ai.enabled = false;
            Vector3 home = transform.position;
            Vector3 radial = home - player.position; radial.y = 0f;
            if (radial.sqrMagnitude < 0.01f) radial = -transform.forward;
            float R = Mathf.Clamp(radial.magnitude, 6.5f, 9f);
            radial.Normalize();
            Vector3 center = home - radial * R;                  // el punto de despegue queda sobre el círculo

            UIManager.Instance?.ShowMessage($"¡{(boss != null ? boss.bossName : "El dragón")} alza el vuelo!  Escapa del anillo de fuego", 2.5f);
            MageAudio.PlayBossRoar(transform.position, roarPitch * 0.9f);
            roarUntil = Time.time + 1f; spreadUntil = Time.time + 1.4f;
            for (float t = 0f; t < 0.9f; t += Time.deltaTime) { crouch = Mathf.Clamp01(t / 0.6f); yield return null; }
            crouch = 0f;
            Dust(home, 40, 3.5f);
            CameraShake3D.Shake(0.2f, 0.4f);
            flyHeight = 5.5f; flying = true;
            yield return new WaitForSeconds(0.8f);

            float a0 = Mathf.Atan2(radial.z, radial.x);
            float sign = Random.value < 0.5f ? -1f : 1f;
            float duration = 2f * Mathf.PI * R / 9f;           // ~9 m/s
            float lastDrop = -10f;
            bool thrown = false;
            float groundY = home.y;
            for (float t = 0f; t < duration && !hs.IsDead; t += Time.deltaTime)
            {
                float u = t / duration;
                float a = a0 + sign * 2f * Mathf.PI * u;
                Vector3 pos = center + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * R;
                if (Physics.Raycast(pos + Vector3.up * 20f, Vector3.down, out RaycastHit g, 40f, groundMask, QueryTriggerInteraction.Ignore)) groundY = g.point.y;
                pos.y = Mathf.Lerp(transform.position.y, groundY, Time.deltaTime * 6f);
                Vector3 tangent = new Vector3(-Mathf.Sin(a), 0f, Mathf.Cos(a)) * sign;
                transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(tangent), Time.deltaTime * 8f);
                transform.position = pos;

                // Anillo de fuego con tres huecos (a 60°, 180° y 300° de la vuelta) para poder escapar.
                float deg = u * 360f;
                bool gap = ((deg + 60f) % 120f) < 26f;
                if (!gap && t - lastDrop >= 1.5f / 9f)
                {
                    lastDrop = t;
                    if (RuntimeMaterials.Ground(pos, out Vector3 gp))
                        DragonHazards.FirePatch(gp, 1.15f, duration - t + 3.5f, ringFireDamage);
                }
                if (!thrown && u >= 0.5f && player != null)
                {
                    thrown = true;
                    StartCoroutine(GiantFireball());
                }
                yield return null;
            }
            // Vuelve a su sitio y aterriza
            Vector3 back = transform.position;
            for (float t = 0f; t < 0.6f; t += Time.deltaTime)
            {
                transform.position = Vector3.Lerp(back, home, t / 0.6f);
                FacePlayer(4f);
                yield return null;
            }
            transform.position = home;
            flying = false; flyHeight = HoverHeight;
            yield return new WaitForSeconds(0.5f);
            CameraShake3D.Shake(0.35f, 0.5f);
            Dust(home, 46, 3.2f);
            if (ai != null) ai.enabled = aiWas;
            busy = false;
        }

        /// Bola de fuego gigante en parábola desde la boca: marca en el suelo dónde caerá (se puede esquivar).
        IEnumerator GiantFireball()
        {
            var h = heads[0];
            Cast(h, h.rig.spec.breathCore, h.rig.spec.breathGlow, 0.45f);
            yield return new WaitForSeconds(0.45f);
            if (player == null || hs.IsDead) yield break;
            Vector3 from = h.rig.mouth.position;
            Vector3 target = GroundPoint(BossKit.Predict(player, 0.5f));
            var ball = new GameObject("BolaGigante");
            RuntimeMaterials.Prim(PrimitiveType.Sphere, "Nucleo", ball.transform, Vector3.zero, Vector3.one * 1.5f, RuntimeMaterials.Glow(h.rig.spec.breathCore), false);
            RuntimeMaterials.Prim(PrimitiveType.Sphere, "Halo", ball.transform, Vector3.zero, Vector3.one * 2.3f, RuntimeMaterials.GlowTransparent(new Color(1f, 0.45f, 0.1f, 0.3f)), false);
            var l = ball.AddComponent<Light>(); l.type = LightType.Point; l.color = h.rig.spec.breathGlow; l.range = 8f; l.intensity = 3f; l.shadows = LightShadows.None;
            var trail = ball.AddComponent<TrailRenderer>();
            trail.time = 0.5f; trail.startWidth = 1.6f; trail.endWidth = 0f;
            trail.sharedMaterial = RuntimeMaterials.Glow(h.rig.spec.breathGlow); trail.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            ArcProjectile.Launch(ball, from, target, 1.4f, 1.5f, giantFireballDamage, 2.2f, h.rig.spec.breathGlow);
            GolemAudio.Play("golem_lanzar", from, 0.9f, 0.7f);
        }

        /// HIDRAKHAN · Hilera de hielo (congela al pisarla) o de fuego (ancha, quema 3,5 s) que brota por el suelo
        /// desde debajo de la cabeza hacia el mago, como los picos de tierra del Gólem. En la fase 2 el hielo sale
        /// en dos hileras abiertas en abanico.
        IEnumerator PillarAttack(bool ice)
        {
            busy = true;
            var h = HeadFor(ice);
            var spec = h.rig.spec;
            Cast(h, spec.breathCore, spec.breathGlow, 0.6f);
            MageAudio.PlayBossRoar(transform.position, roarPitch * (ice ? 1.25f : 1.05f));
            yield return new WaitForSeconds(0.6f);
            if (player == null || hs.IsDead) { busy = false; yield break; }
            Vector3 target = player.position;
            Vector3 from = h.rig.mouth.position; from.y = transform.position.y;
            if (ice && phase2)
            {
                Vector3 to = target - from; to.y = 0f;
                foreach (float a in new[] { -16f, 16f })
                    DragonHazards.PillarLine(this, from, from + Quaternion.Euler(0f, a, 0f) * to, true, pillarIceDamage);
            }
            else DragonHazards.PillarLine(this, from, target, ice, ice ? pillarIceDamage : pillarFireDamage);
            HitFX.Spark(h.rig.mouth.position, spec.breathGlow, 0.8f);
            yield return new WaitForSeconds(0.5f);
            busy = false;
        }

        /// HIDRAKHAN (fase 2) · Las dos cabezas rugen al cielo y caen meteoritos en un círculo pequeño junto al mago.
        IEnumerator MeteorShower()
        {
            busy = true;
            UIManager.Instance?.ShowMessage("¡Lluvia de meteoritos!  Muévete", 2f);
            roarUntil = Time.time + 1.3f; spreadUntil = Time.time + 1.6f;
            MageAudio.PlayBossRoar(transform.position, roarPitch * 0.8f);
            foreach (var h in heads) Cast(h, h.rig.spec.breathCore, h.rig.spec.breathGlow, 1.1f);
            yield return new WaitForSeconds(1.2f);
            if (player != null && !hs.IsDead)
                DragonHazards.Meteors(this, GroundPoint(player.position), 6, 4f, meteorDamage);
            yield return new WaitForSeconds(0.6f);
            busy = false;
        }


        void OnDied()
        {
            foreach (var h in heads) if (h.glow != null) Destroy(h.glow);
            var c = heads.Count > 0 ? heads[0].rig.spec.breathGlow : new Color(1f, 0.5f, 0.1f);
            if (rig != null && rig.model != null) HitFX.Explosion(rig.model.position, 2.4f * size, c);
        }

        // ------------------------------------------------------------------ animación
        void Animate()
        {
            float t = Time.time, dt = Mathf.Max(Time.deltaTime, 0.0001f);
            Vector3 v = (transform.position - lastPos) / dt; lastPos = transform.position;
            v.y = 0f;
            float speed = v.magnitude;
            float fwd = Vector3.Dot(v, transform.forward);
            float walk = Mathf.Clamp01(speed / 1.5f);
            stepPhase += dt * speed * 2.4f / Mathf.Max(0.5f, size);
            bool quadruped = !rig.wyvern;

            // Altura: vuelo con aleteo o de pie sobre las patas (con el sube y baja de cada paso)
            float flapSpeed = flying ? 4.2f : 0f;
            flapPhase += dt * flapSpeed;
            float stroke = Mathf.Sin(flapPhase + 0.35f * Mathf.Sin(flapPhase));     // bajada más rápida que la subida
            float stepBob = (Mathf.Abs(Mathf.Sin(stepPhase)) - 0.5f) * 0.07f * walk;
            float targetY = flying ? flyHeight + Mathf.Sin(t * 1.4f) * 0.2f - stroke * 0.12f
                                   : groundHeight + Mathf.Sin(t * 1.8f) * 0.02f + stepBob - crouch * 0.15f;
            var mp = rig.model.localPosition;
            mp.y = Mathf.Lerp(mp.y, targetY, dt * (flying ? 4f : 6f));
            rig.model.localPosition = mp;
            if (col != null) col.center = new Vector3(0f, mp.y, 0f);

            float lean = Mathf.Clamp(fwd * 4f, -12f, 12f);
            float roll = flying ? 0f : Mathf.Sin(stepPhase) * 2.5f * walk;
            float pitch = flying ? lean : lean * 0.4f + crouch * 6f;
            rig.model.localRotation = Quaternion.Slerp(rig.model.localRotation, Quaternion.Euler(pitch, swipeYaw, roll), swipeYaw != 0f ? 1f : dt * 5f);

            // Respiración
            float breath = Mathf.Sin(t * 1.6f);
            rig.torso.localScale = new Vector3(1f + breath * 0.015f, 1f + breath * 0.025f, 1f);

            // Alas
            Quaternion wl, wr;
            float wingRate = 4f;
            if (flying)
            {
                float raise = 12f + 40f * stroke;
                float sweep = -6f * stroke;
                wl = Quaternion.Euler(0f, -sweep, -raise);
                wr = Quaternion.Euler(0f, sweep, raise);
                wingRate = 14f;
            }
            else if (Time.time < spreadUntil)
            {
                float f = Mathf.Sin(t * 6f) * 8f;                // abiertas y temblando (rugido, furia)
                wl = Quaternion.Euler(0f, -5f, -(32f + f));
                wr = Quaternion.Euler(0f, 5f, 32f + f);
                wingRate = 6f;
            }
            else if (quadruped)
            {
                float idle = Mathf.Sin(t * 1.2f) * 3f + breath * 2f;
                wl = Quaternion.Euler(0f, -55f, -(26f + idle));   // recogidas sobre el lomo, medio abiertas
                wr = Quaternion.Euler(0f, 55f, 26f + idle);
            }
            else
            {
                float idle = Mathf.Sin(t * 1.2f) * 3f;
                wl = Quaternion.Euler(0f, -38f, 52f + idle);     // wyvern: plegadas hacia abajo, la muñeca toca el suelo
                wr = Quaternion.Euler(0f, 38f, -52f - idle);
            }
            rig.wingL.localRotation = Quaternion.Slerp(rig.wingL.localRotation, wl, dt * wingRate);
            rig.wingR.localRotation = Quaternion.Slerp(rig.wingR.localRotation, wr, dt * wingRate);

            // Cuellos y cabezas
            bool awake = boss != null && boss.IsAwake && player != null;
            bool roaring = Time.time < roarUntil;
            for (int j = 0; j < heads.Count; j++)
            {
                var h = heads[j];
                float lower = crouch * 12f + (!flying && h.Busy ? 6f : 0f) - (roaring ? 8f : 0f);
                for (int i = 0; i < h.rig.neck.Count; i++)
                {
                    float yaw = Mathf.Sin(t * 1.1f + j * 1.7f + i * 0.5f) * 5f;
                    float np = Mathf.Sin(t * 1.3f + j + i * 0.4f) * 3f + lower;
                    h.rig.neck[i].localRotation = Quaternion.Slerp(h.rig.neck[i].localRotation, Quaternion.Euler(np, yaw, 0f), dt * 3f);
                }
                if (roaring)
                    h.rig.head.localRotation = Quaternion.Slerp(h.rig.head.localRotation, Quaternion.Euler(-25f, 0f, 0f), dt * 5f);   // cabeza al cielo
                else if (awake)
                {
                    Vector3 look = player.position + Vector3.up - h.rig.head.position;
                    if (look.sqrMagnitude > 0.01f) h.rig.head.rotation = Quaternion.Slerp(h.rig.head.rotation, Quaternion.LookRotation(look), dt * (h.Busy ? 8f : 4f));
                }
                else h.rig.head.localRotation = Quaternion.Slerp(h.rig.head.localRotation, Quaternion.Euler(18f + Mathf.Sin(t * 0.7f + j) * 6f, Mathf.Sin(t * 0.5f + j * 2f) * 15f, 0f), dt * 2f);

                float open = roaring ? 46f + Mathf.Sin(t * 20f) * 3f
                           : h.Casting ? 40f
                           : h.chargeT >= 0f ? Mathf.Clamp01(h.chargeT / 0.7f) * 38f
                           : h.shotsLeft > 0 ? 38f : 3f + Mathf.Sin(t * 1.6f + j) * 3f;
                h.rig.jaw.localRotation = Quaternion.Slerp(h.rig.jaw.localRotation, Quaternion.Euler(open, 0f, 0f), dt * 10f);
            }

            // Cola
            for (int i = 0; i < rig.tail.Count; i++)
            {
                float amp = flying ? 9f : canFly ? 13f : 16f;
                rig.tail[i].localRotation = Quaternion.Euler(3f + Mathf.Sin(t * 1.7f - i * 0.5f) * 3f, Mathf.Sin(t * 1.9f - i * 0.6f) * amp, 0f);
            }

            // Patas: colgando en vuelo; en tierra, paso cruzado (delantera izquierda con trasera derecha y al revés).
            // La rodilla se dobla mientras la pata avanza en el aire.
            for (int k = 0; k < rig.legs.Count; k++)
            {
                float off = (k == 1 || k == 2) ? Mathf.PI : 0f;     // 0 trasera I, 1 trasera D, 2 delantera I, 3 delantera D
                float swing, bend;
                if (flying) { swing = 28f + Mathf.Sin(t * 1.4f + k) * 6f; bend = 18f; }
                else
                {
                    float ph = stepPhase + off;
                    swing = Mathf.Sin(ph) * 26f * walk;
                    bend = Mathf.Max(0f, -Mathf.Cos(ph)) * 32f * walk + crouch * 10f;
                }
                rig.legs[k].localRotation = Quaternion.Slerp(rig.legs[k].localRotation, Quaternion.Euler(swing, 0f, 0f), dt * 8f);
                if (k < rig.knees.Count)
                    rig.knees[k].localRotation = Quaternion.Slerp(rig.knees[k].localRotation, Quaternion.Euler(bend, 0f, 0f), dt * 8f);
            }
        }

        void UpdateFlash()
        {
            if (flash <= 0f) return;
            flash = Mathf.MoveTowards(flash, 0f, Time.deltaTime * 5f);
            foreach (var m in rig.materials) if (m != null) m.SetFloat("_Flash", flash * 0.6f);
        }

        void Dust(Vector3 at, int count, float speed)
        {
            CineGlow.Burst(at + Vector3.up * 0.3f, new Color(0.75f, 0.6f, 0.42f) * 0.7f, count, speed, 0.35f * size, 1.2f, 0.25f);
        }

        void Retreat(Vector3 dir)
        {
            Vector3 next = transform.position + dir * 2.4f * Time.deltaTime;
            if (obstacleMask != 0 && Physics.SphereCast(transform.position + Vector3.up * 1.5f, 0.8f, dir, out _, 1.5f, obstacleMask, QueryTriggerInteraction.Ignore)) return;
            if (!Physics.Raycast(next + Vector3.up * 3f, Vector3.down, out RaycastHit hit, 8f, groundMask, QueryTriggerInteraction.Ignore)) return;
            next.y = hit.point.y;
            transform.position = next;
        }

        void FacePlayer(float speed)
        {
            Vector3 to = player.position - transform.position; to.y = 0f;
            if (to.sqrMagnitude > 0.01f) transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(to), Time.deltaTime * speed);
        }

        void OnDestroy()
        {
            foreach (var h in heads) if (h.glow != null) Destroy(h.glow);
            if (rig != null) foreach (var m in rig.materials) if (m != null) Destroy(m);
        }
    }
}
