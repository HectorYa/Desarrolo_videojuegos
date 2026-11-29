using UnityEngine;

namespace MageHero
{
    /// Música de pelea que entra con fundido y baja el ambiente del nivel mientras suena:
    ///  - Volcán (Resources/Audio/Persecucion): mientras el Elemental de Obsidiana pelea o algún enemigo persigue al jugador.
    ///  - Otoño, Desierto y Costa Chatarra (Resources/Audio/Corre): mientras el jefe (Gólem de Piedra o los dragones
    ///    Azhar e Hidrakhan) está despierto y el mago está cerca peleando con él.
    /// Se apaga con fundido al terminar la pelea, si el mago huye lejos o si muere.
    public class ChaseMusic : MonoBehaviour
    {
        public enum Mode { Volcano, LevelBoss }

        [SerializeField] float volume = 0.6f;
        [SerializeField] float fadeIn = 0.8f;      // segundos para subir
        [SerializeField] float fadeOut = 2.0f;     // segundos para bajar
        [SerializeField] float ambienceDuck = 0.35f;   // fracción del ambiente mientras suena
        [SerializeField] float releaseDelay = 2.5f;    // sigue sonando un poco tras perder al enemigo
        [Tooltip("Modo LevelBoss: la música suena mientras el mago esté a menos de esto del jefe despierto.")]
        [SerializeField] float bossEngageRange = 32f;

        AudioSource music, ambience;
        float ambienceBase, lastChaseTime = -100f;
        Mode mode = Mode.Volcano;
        string clipName = "Persecucion";
        ObsidianBoss boss;
        FinalBoss levelBoss;
        HealthSystem playerHealth;
        float nextLookup;

        public static void Attach(GameObject host, AudioSource ambienceSource, Mode mode = Mode.Volcano, string clipName = "Persecucion")
        {
            var c = host.GetComponent<ChaseMusic>();
            if (c == null) c = host.AddComponent<ChaseMusic>();
            c.ambience = ambienceSource;
            c.ambienceBase = 0.35f;                 // volumen base del ambiente (se multiplica por el ajuste "Música")
            c.mode = mode;
            c.SetClip(clipName);
        }

        void SetClip(string name)
        {
            clipName = name;
            var clip = Resources.Load<AudioClip>("Audio/" + name);
            if (clip == null) { Debug.LogError($"Could not load clip 'Audio/{name}'.", this); enabled = false; return; }
            if (music == null)
            {
                music = gameObject.AddComponent<AudioSource>();
                music.loop = true;
                music.playOnAwake = false;
                music.spatialBlend = 0f;
                music.volume = 0f;
            }
            music.clip = clip;
            enabled = true;
        }

        void Update()
        {
            if (music == null) return;
            if (Time.time >= nextLookup)
            {
                nextLookup = Time.time + 1f;
                if (mode == Mode.Volcano && boss == null) boss = FindAnyObjectByType<ObsidianBoss>();
                if (mode == Mode.LevelBoss && levelBoss == null) levelBoss = FindAnyObjectByType<FinalBoss>();
                if (playerHealth == null)
                {
                    var p = GameObject.FindWithTag("Player");
                    if (p != null) playerHealth = p.GetComponentInParent<HealthSystem>();
                }
            }

            bool playerAlive = playerHealth == null || !playerHealth.IsDead;
            bool fighting;
            if (mode == Mode.Volcano)
            {
                bool bossFighting = boss != null && (boss.CurrentState == ObsidianBoss.State.Waking || boss.CurrentState == ObsidianBoss.State.Fight);
                fighting = bossFighting || EnemyAI3D.AnyChasing;
            }
            else fighting = LevelBossFighting();
            if (playerAlive && fighting) lastChaseTime = Time.time;
            bool chasing = Time.time - lastChaseTime < releaseDelay;

            float mv = GameSettings.Music;
            float target = chasing ? volume * mv : 0f;
            float rate = Mathf.Max(0.01f, volume * mv) / Mathf.Max(0.05f, chasing ? fadeIn : fadeOut);
            music.volume = Mathf.MoveTowards(music.volume, target, rate * Time.unscaledDeltaTime);

            if (music.volume > 0.001f) { if (!music.isPlaying) music.Play(); }
            else if (music.isPlaying) music.Stop();   // la próxima persecución empieza desde el inicio

            if (ambience != null)
                ambience.volume = ambienceBase * mv * Mathf.Lerp(1f, ambienceDuck, volume * mv > 0.001f ? music.volume / (volume * mv) : 0f);
        }

        /// Gólem o dragón despierto, vivo y con el mago cerca (si el mago huye lejos, la música se apaga).
        bool LevelBossFighting()
        {
            if (levelBoss == null || !levelBoss.IsAwake || playerHealth == null) return false;
            var hs = levelBoss.GetComponent<HealthSystem>();
            if (hs == null || hs.IsDead) return false;
            Vector3 d = playerHealth.transform.position - levelBoss.transform.position; d.y = 0f;
            return d.magnitude <= bossEngageRange;
        }
    }
}
