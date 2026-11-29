using UnityEngine;
using UnityEngine.Events;

namespace MageHero
{
    /// Vida, última posición segura, penalización por agua, derrota y recuperación ante caídas.
    [RequireComponent(typeof(CharacterController))]
    public class PlayerSafety : MonoBehaviour
    {
        [Min(1)] public int maxHealth = 3;
        public float killY = -30f;
        [SerializeField] float safeRecordInterval = 0.25f;
        [SerializeField] float waterMargin = 3f;
        [SerializeField] float maxSafeSlope = 25f;

        public UnityEvent onPenalty, onDefeated, onRespawn;
        public int Health { get; private set; }

        CharacterController cc;
        PlayerController pc;
        GroundSensor sensor;
        Vector3 lastSafe;
        float nextRecord;
        int waterMask;

        void Awake()
        {
            cc = GetComponent<CharacterController>();
            pc = GetComponent<PlayerController>();
            sensor = GetComponentInChildren<GroundSensor>();
            waterMask = GameLayers.Mask(GameLayers.Water);
            Health = maxHealth;
            lastSafe = transform.position;
        }

        void Update()
        {
            if (Time.time >= nextRecord && cc.isGrounded &&
                (sensor == null || sensor.SlopeAngle < maxSafeSlope) &&
                !Physics.CheckSphere(transform.position, waterMargin, waterMask, QueryTriggerInteraction.Collide))
            {
                lastSafe = transform.position;
                nextRecord = Time.time + safeRecordInterval;
            }
            if (transform.position.y < killY) RespawnAtSafe();
            CheckStuck();
        }

        // ------------------------------------------------------------------ anti-atasco
        // Si el mago queda encajado (sobre el agua del río, o intentando moverse sin avanzar junto al agua o en una
        // ladera), vuelve a la última posición segura. Antes podía quedarse clavado para siempre en la orilla.
        [Header("Anti-atasco")]
        [SerializeField] float stuckSeconds = 1.5f;
        [SerializeField] float onWaterSeconds = 1.0f;
        float stuckTime, onWaterTime;
        Vector3 stuckAnchor;

        void CheckStuck()
        {
            var ui = UIManager.Instance;
            bool busy = (pc != null && !pc.enabled) || (ui != null && (ui.IsModalOpen || ui.InCinematic))
                        || GameOverScreen.IsOpen || PauseMenu.IsOpen || Time.timeScale <= 0f;
            if (busy) { stuckTime = onWaterTime = 0f; stuckAnchor = transform.position; return; }

            // 1) De pie sobre el agua del río (el cauce es sólido y está entre muros: no hay salida).
            onWaterTime = OnWater() ? onWaterTime + Time.deltaTime : 0f;
            if (onWaterTime > onWaterSeconds) { Unstick(); return; }

            // 2) Quiere moverse pero no avanza, junto al agua o en una pendiente demasiado empinada.
            bool trying = pc != null && pc.NormalizedSpeed > 0.15f;
            Vector3 moved = transform.position - stuckAnchor; moved.y = 0f;
            if (!trying || moved.magnitude > 0.35f) { stuckTime = 0f; stuckAnchor = transform.position; return; }
            // Solo en laderas demasiado empinadas (como la orilla del río): empujar una baranda o un muro en terreno
            // normal no cuenta como atasco.
            bool risky = sensor != null && sensor.IsGrounded && sensor.SlopeAngle > cc.slopeLimit;
            stuckTime = risky ? stuckTime + Time.deltaTime : 0f;
            if (stuckTime > stuckSeconds) Unstick();
        }

        bool OnWater()
        {
            if (waterMask == 0) return false;
            Vector3 feet = cc.bounds.center + Vector3.down * (cc.bounds.extents.y - 0.05f);
            int solid = waterMask;
            if (GameLayers.Exists(GameLayers.Environment)) solid |= GameLayers.Mask(GameLayers.Environment);
            if (GameLayers.Exists(GameLayers.Obstacles)) solid |= GameLayers.Mask(GameLayers.Obstacles);
            if (!Physics.Raycast(feet + Vector3.up * 0.4f, Vector3.down, out RaycastHit hit, 1.0f, solid, QueryTriggerInteraction.Ignore)) return false;
            return ((1 << hit.collider.gameObject.layer) & waterMask) != 0;   // lo primero bajo los pies es el agua
        }

        void Unstick()
        {
            stuckTime = onWaterTime = 0f;
            RespawnAtSafe();
            stuckAnchor = transform.position;
            UIManager.Instance?.ShowMessage("¡Uf! Volviste a tierra firme.", 2f);
        }

        public void OnWater(WaterZone zone)
        {
            if (zone.policy == WaterPolicy.Defeat) { Defeat(); return; }
            Health = Mathf.Max(0, Health - zone.damage);
            onPenalty.Invoke();
            if (Health <= 0) Defeat(); else RespawnAtSafe();
        }

        public void Defeat()
        {
            Health = 0;
            onDefeated.Invoke(); // el GameManager decide: pantalla de derrota, reiniciar nivel, etc.
        }

        public void RespawnAtSafe()
        {
            cc.enabled = false;                       // el CharacterController no permite teletransporte con el componente activo
            transform.position = lastSafe + Vector3.up * 0.1f;
            cc.enabled = true;
            if (pc != null) pc.ResetMotion();
            onRespawn.Invoke();
        }

        public void ResetHealth() => Health = maxHealth;
    }
}
