using System.Collections;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace MageHero
{
    /// Director de la progresión en cada nivel (se crea solo al cargar una escena con el mago):
    ///  1) Cuenta los enemigos derrotados → el mago sube de nivel cada 4 (PlayerLevel).
    ///  2) Cada 2 derrotas sube la AMENAZA: los enemigos vivos y los que aparezcan después suben de nivel
    ///     (más daño, atacan más rápido, color más oscuro) y se ofrece un RETO MATEMÁTICO (tecla R) que,
    ///     si se resuelve bien, sube al mago un nivel. Si la amenaza supera al mago en 2 niveles, el reto se abre solo.
    ///  3) Los enemigos derrotados pueden soltar un Tomo de curación (HealingTome).
    ///  4) Construye el camino iluminado hacia el jefe final (BossPath).
    public class ProgressionManager : MonoBehaviour
    {
        public static ProgressionManager Instance { get; private set; }

        [Header("Tomo de curación")]
        [Range(0f, 1f)] public float tomeDropChance = 0.35f;
        [Tooltip("Probabilidad extra si el mago tiene menos de la mitad de la vida.")]
        [Range(0f, 1f)] public float tomeLowHealthBonus = 0.25f;

        [Header("Enemigos a distancia")]
        [Tooltip("Magos oscuros al empezar el nivel.")]
        public int evilMagesAtStart = 2;
        [Tooltip("Máximo de magos oscuros vivos a la vez.")]
        public int maxEvilMages = 5;
        [Tooltip("Probabilidad de que un enemigo numérico nuevo ataque a distancia (desde amenaza 2).")]
        [Range(0f, 1f)] public float rangedNumberChance = 0.25f;

        [Tooltip("Segundos (mín, máx) entre apariciones al azar de magos oscuros cerca del jugador.")]
        public Vector2 randomMageInterval = new Vector2(25f, 50f);

        [Header("Pociones de escudo")]
        [Range(0f, 1f)] public float shieldDropChance = 0.18f;
        public int shieldPotionsAtStart = 3;

        [Header("Reto matemático")]
        public float failedChallengeCooldown = 15f;
        [Tooltip("Si la amenaza supera al mago en estos niveles, el reto se abre automáticamente.")]
        public int forceChallengeGap = 2;

        public int Kills { get; private set; }
        public int ThreatLevel { get; private set; } = 1;
        public int PendingChallenges { get; private set; }

        PlayerLevel player;
        HealthSystem playerHealth;
        ArithmeticEquation challenge;
        int challengeAttempts;
        float challengeLockedUntil;
        bool forceQueued;

        // HUD
        Text levelText, xpText, threatText, bannerText;
        Image xpFill;
        GameObject banner;
        GameObject levelPanel;

        // ------------------------------------------------------------------ arranque automático
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Init()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (GameObject.FindWithTag("Player") == null) return;           // menú principal
            if (FindAnyObjectByType<ProgressionManager>() == null)
                new GameObject("ProgressionManager").AddComponent<ProgressionManager>();
        }

        void Awake() => Instance = this;

        IEnumerator Start()
        {
            yield return null;                                               // deja que CombatBootstrap prepare mago y enemigos
            var tagged = GameObject.FindWithTag("Player");
            if (tagged == null) { enabled = false; yield break; }
            var cc = tagged.GetComponentInParent<CharacterController>();
            var go = cc != null ? cc.gameObject : tagged;
            playerHealth = go.GetComponent<HealthSystem>();
            if (playerHealth == null) { enabled = false; yield break; }
            player = go.GetComponent<PlayerLevel>();
            if (player == null) player = go.AddComponent<PlayerLevel>();
            player.Changed += RefreshHud;

            HealthSystem.AnyDied += OnAnyDied;
            BuildHud();
            BossPath.BuildForCurrentLevel();
            StartCoroutine(GuideDots.AutoShowAtLevelStart());    // puntos guía hasta el jefe (en el Nivel 1, tras el tutorial)
            for (int i = 0; i < evilMagesAtStart; i++) SpawnEvilMage(Random.value < 0.5f ? 1 : 2);
            StartCoroutine(RandomEvilMages());
            PlaceShieldPotions();
            StartCoroutine(ScanEnemies());
            RefreshHud();
        }

        void OnDestroy()
        {
            HealthSystem.AnyDied -= OnAnyDied;
            if (Instance == this) Instance = null;
        }

        // ------------------------------------------------------------------ enemigos
        /// Da nivel a cada enemigo nuevo (los del nivel al empezar y los que genera EnemySpawner).
        IEnumerator ScanEnemies()
        {
            var wait = new WaitForSeconds(0.5f);
            while (true)
            {
                foreach (var hs in HealthSystem.Alive)
                {
                    if (hs == null || hs.team != Team.Enemy || hs.GetComponent<EnemyLevel>() != null) continue;
                    var el = hs.gameObject.AddComponent<EnemyLevel>();
                    el.SetLevel(LevelForNewEnemy(), refill: true);
                    // Desde la amenaza 2, algunos enemigos numéricos también lanzan orbes.
                    if (ThreatLevel >= 2 && hs.GetComponent<EnemyCaster3D>() == null && hs.GetComponent<NumberEnemy>() != null
                        && hs.GetComponent<FinalBoss>() == null && Random.value < rangedNumberChance)
                    {
                        var c = hs.gameObject.AddComponent<EnemyCaster3D>();
                        c.orbColor = new Color(1f, 0.45f, 0.15f);
                        c.castRange = 11f;
                        c.castHeight = 1.6f;
                        el.SetLevel(el.Level, refill: false);         // aplica daño/cadencia del orbe según su nivel
                    }
                }
                yield return wait;
            }
        }

        int LevelForNewEnemy()
        {
            // Al empezar: casi todos Nv1 y algunos Nv2. Después: nivel de amenaza o uno menos, al azar.
            if (Kills == 0) return Random.value < 0.3f ? 2 : 1;
            return LevelStats.Clamp(Random.Range(ThreatLevel - 1, ThreatLevel + 1));
        }

        void OnAnyDied(HealthSystem hs)
        {
            if (hs == null || hs.team != Team.Enemy) return;
            Kills++;
            var el = hs.GetComponent<EnemyLevel>();
            bool isBoss = hs.GetComponent<FinalBoss>() != null || (el != null && el.isBoss);
            if (!isBoss) player.RewardKill(el != null ? el.Level : 1);
            player.RegisterKill();
            TryDropTome(hs);
            HitFX.Explosion(hs.transform.position + Vector3.up * 1f, hs.GetComponent<FinalBoss>() != null ? 2.2f : 1.1f, new Color(0.7f, 0.3f, 1f));

            int newThreat = LevelStats.Clamp(1 + Kills / LevelStats.KillsPerThreatLevel);
            if (newThreat > ThreatLevel)
            {
                ThreatLevel = newThreat;
                StrengthenAliveEnemies();
                if (EvilMage.All.Count < maxEvilMages) SpawnEvilMage(ThreatLevel);
                if (!player.IsMax) PendingChallenges++;
                UIManager.Instance?.ShowMessage($"¡Los enemigos se volvieron más fuertes!  Amenaza Nv {ThreatLevel}", 3f);
                if (ThreatLevel - player.Level >= forceChallengeGap) forceQueued = true;
            }
            RefreshHud();
        }

        /// Coloca un mago oscuro en una zona del nivel alejada del mago (25-70 m) con suelo caminable.
        void SpawnEvilMage(int level)
        {
            var info = FindAnyObjectByType<LevelInfo>();
            if (info == null || info.zones == null || info.zones.Length == 0 || playerHealth == null) return;
            Vector3 pp = playerHealth.transform.position;
            for (int attempt = 0; attempt < 20; attempt++)
            {
                var z = info.zones[Random.Range(0, info.zones.Length)];
                Vector2 off = Random.insideUnitCircle * 8f;
                var p = new Vector3(z.position.x + off.x, pp.y, z.position.y + off.y);
                float d = Vector2.Distance(new Vector2(p.x, p.z), new Vector2(pp.x, pp.z));
                if (d < 25f || d > 70f) continue;
                if (!RuntimeMaterials.Ground(p, out var g)) continue;
                EvilMage.Spawn(g, LevelStats.Clamp(level));
                return;
            }
        }

        void StrengthenAliveEnemies()
        {
            foreach (var hs in HealthSystem.Alive)
            {
                if (hs == null || hs.team != Team.Enemy) continue;
                var el = hs.GetComponent<EnemyLevel>();
                if (el != null && !el.isBoss && el.Level < ThreatLevel) el.SetLevel(ThreatLevel, refill: false);
            }
        }

        /// Magos oscuros que aparecen al azar cerca del jugador cada cierto tiempo (más dificultad).
        IEnumerator RandomEvilMages()
        {
            while (true)
            {
                yield return new WaitForSeconds(Random.Range(randomMageInterval.x, randomMageInterval.y));
                var ui = UIManager.Instance;
                // Tampoco durante la cinemática de apertura ni el tutorial del Gólem (el jugador aún está aprendiendo).
                bool busy = ui == null || ui.IsModalOpen || ui.InCinematic || GameOverScreen.IsOpen
                            || IntroCinematic.IsPlaying || GolemTutorial.IsRunning;
                if (busy || playerHealth == null || playerHealth.IsDead || EvilMage.All.Count >= maxEvilMages) continue;
                Vector3 pp = playerHealth.transform.position;
                for (int attempt = 0; attempt < 12; attempt++)
                {
                    Vector2 dir = Random.insideUnitCircle.normalized * Random.Range(20f, 32f);
                    if (!RuntimeMaterials.Ground(pp + new Vector3(dir.x, 0f, dir.y), out var g)) continue;
                    EvilMage.Spawn(g, LevelStats.Clamp(Random.Range(ThreatLevel - 1, ThreatLevel + 1)));
                    HitFX.Explosion(g + Vector3.up, 1.2f, new Color(0.6f, 0.2f, 1f));
                    ui.ShowMessage("¡Un mago oscuro apareció cerca!", 2.5f);
                    break;
                }
            }
        }

        /// Reparte pociones de escudo por zonas del mapa al empezar el nivel.
        void PlaceShieldPotions()
        {
            var info = FindAnyObjectByType<LevelInfo>();
            if (info == null || info.zones == null || info.zones.Length == 0) return;
            int placed = 0;
            for (int attempt = 0; attempt < 30 && placed < shieldPotionsAtStart; attempt++)
            {
                var z = info.zones[Random.Range(0, info.zones.Length)];
                Vector2 off = Random.insideUnitCircle * 6f;
                if (!RuntimeMaterials.Ground(new Vector3(z.position.x + off.x, 0f, z.position.y + off.y), out var g)) continue;
                ShieldPotion.Spawn(g, 0f);
                placed++;
            }
        }

        void TryDropTome(HealthSystem enemy)
        {
            var el = enemy.GetComponent<EnemyLevel>();
            float chance = tomeDropChance + (playerHealth.Normalized < 0.5f ? tomeLowHealthBonus : 0f);
            if ((el != null && el.isBoss) || Random.value < chance)
                HealingTome.Spawn(enemy.transform.position);
            else if (Random.value < shieldDropChance)
                ShieldPotion.Spawn(enemy.transform.position, 30f);
        }

        // ------------------------------------------------------------------ reto matemático
        void Update()
        {
            if (player == null) return;
            var ui = UIManager.Instance;
            bool busy = ui == null || ui.IsModalOpen || ui.InCinematic || GameOverScreen.IsOpen || MapOverlay.IsOpen || PauseMenu.IsOpen || BossVictoryScreen.IsOpen;

            if (forceQueued && !busy && PendingChallenges > 0 && Time.time >= challengeLockedUntil)
            {
                forceQueued = false;
                ui.ShowMessage("¡La amenaza te supera! Resuelve el reto para subir de nivel.", 2.5f);
                OpenChallenge();
            }
            var kb = Keyboard.current;
            if (kb != null && kb.rKey.wasPressedThisFrame && !busy) OpenChallenge();

            // Durante las cinemáticas (puente, jefe) el panel de nivel del personaje no debe verse.
            bool cine = ui != null && ui.InCinematic;
            if (levelPanel != null && levelPanel.activeSelf == cine) levelPanel.SetActive(!cine);

            if (banner != null)
            {
                bool show = PendingChallenges > 0 && !player.IsMax && !cine;
                if (banner.activeSelf != show) banner.SetActive(show);
                if (show)
                {
                    float left = challengeLockedUntil - Time.time;
                    bannerText.text = left > 0f
                        ? $"Reto matemático disponible en {Mathf.CeilToInt(left)} s"
                        : $"¡Reto matemático disponible! Pulsa  R  para subir a Nivel {player.Level + 1}";
                    var c = bannerText.color; c.a = 0.75f + 0.25f * Mathf.Sin(Time.unscaledTime * 5f); bannerText.color = c;
                }
            }
        }

        public void OpenChallenge()
        {
            var ui = UIManager.Instance;
            if (ui == null || player == null) return;
            if (player.IsMax) { PendingChallenges = 0; ui.ShowMessage("Ya eres Nivel 5, el máximo.", 2f); RefreshHud(); return; }
            if (PendingChallenges <= 0) { ui.ShowMessage("Aún no hay reto: derrota enemigos para desbloquearlo.", 2f); return; }
            if (Time.time < challengeLockedUntil) { ui.ShowMessage($"Espera {Mathf.CeilToInt(challengeLockedUntil - Time.time)} s para otro intento.", 2f); return; }

            challenge = ArithmeticEquation.Random();
            challengeAttempts = 0;
            var labels = new string[4];
            for (int i = 0; i < 4; i++) labels[i] = challenge.options[i].ToString();
            ui.OpenQuiz(new UIManager.QuizData
            {
                title = "Reto matemático",
                subtitle = $"Resuélvelo para subir a Nivel {player.Level + 1} y enfrentar a los enemigos de Nv {ThreatLevel}",
                question = challenge.text,
                options = labels
            }, OnChallengeAnswer, OnChallengeExit);
        }

        void OnChallengeAnswer(int index)
        {
            var ui = UIManager.Instance;
            if (index == challenge.correctIndex)
            {
                ui.LockQuiz(index, "¡Correcto! Tu magia se fortalece.");
                PendingChallenges = Mathf.Max(0, PendingChallenges - 1);
                StartCoroutine(CloseThen(1.1f, () => player.LevelUp("con el Reto matemático")));
                return;
            }
            challengeAttempts++;
            if (challengeAttempts >= 2)
            {
                challengeLockedUntil = Time.time + failedChallengeCooldown;
                ui.LockQuiz(challenge.correctIndex, $"La respuesta era {challenge.answer}. Podrás intentarlo de nuevo en {failedChallengeCooldown:0} s (R).");
                StartCoroutine(CloseThen(2.2f, null));
            }
            else ui.MarkOptionWrong(index, $"Incorrecto. {challenge.tip} Te queda 1 intento.");
            RefreshHud();
        }

        void OnChallengeExit() => UIManager.Instance?.ShowMessage("Pulsa R cuando quieras intentar el reto.", 2.5f);

        IEnumerator CloseThen(float seconds, System.Action after)
        {
            yield return new WaitForSecondsRealtime(seconds);
            UIManager.Instance?.CloseQuiz(false);
            after?.Invoke();
            RefreshHud();
        }

        // ------------------------------------------------------------------ HUD
        void BuildHud()
        {
            var hud = GameObject.Find("HUD");
            if (hud == null) return;
            var old = hud.transform.Find("LevelPanel"); if (old != null) Destroy(old.gameObject);
            old = hud.transform.Find("ChallengeBanner"); if (old != null) Destroy(old.gameObject);

            // Panel de nivel, junto a la barra de vida (abajo a la izquierda), con el estilo del menú.
            var panel = MenuStyle.HudPanel("LevelPanel", hud.transform, MenuStyle.Blue);
            levelPanel = panel.gameObject;          // PR #5: se oculta durante la escena del puente
            var prt = panel.rectTransform; prt.anchorMin = prt.anchorMax = prt.pivot = Vector2.zero;
            prt.anchoredPosition = new Vector2(354f, 14f); prt.sizeDelta = new Vector2(270f, 64f);
            var psh = panel.gameObject.AddComponent<Shadow>(); psh.effectColor = new Color(0, 0, 0, .45f); psh.effectDistance = new Vector2(0, -5);

            var star = MenuStyle.Image("Star", panel.transform, MenuStyle.Circle(Color.Lerp(MenuStyle.Blue, Color.white, .3f), MenuStyle.BlueDark, Color.white, 64, 4), Color.white);
            var srt = star.rectTransform; srt.anchorMin = srt.anchorMax = srt.pivot = new Vector2(0f, .5f); srt.anchoredPosition = new Vector2(8f, 0f); srt.sizeDelta = new Vector2(46f, 46f);
            var sl = MenuStyle.Label(star.transform, "★", 26, MenuStyle.Gold, MenuStyle.BlueDark);
            MenuStyle.Stretch(sl.rectTransform);

            levelText = MenuStyle.Label(panel.transform, "NIVEL 1", 18, MenuStyle.Gold, new Color(0, 0, 0, .65f), true, TextAnchor.UpperLeft);
            Place(levelText.rectTransform, new Vector2(0, 1), new Vector2(62, -5), new Vector2(120, 24));
            threatText = MenuStyle.Label(panel.transform, "Amenaza Nv 1", 13, Color.white, new Color(0, 0, 0, .65f), true, TextAnchor.UpperRight);
            Place(threatText.rectTransform, new Vector2(1, 1), new Vector2(-12, -8), new Vector2(120, 20), new Vector2(1, 1));

            var bar = MenuStyle.Bar("XpBg", panel.transform, new Color(0.5f, 0.78f, 1f, 1f), out var fillRt);
            var bg = bar.rectTransform;
            bg.anchorMin = new Vector2(0, 0); bg.anchorMax = new Vector2(1, 0); bg.pivot = new Vector2(.5f, 0);
            bg.offsetMin = new Vector2(62, 9); bg.offsetMax = new Vector2(-12, 27);
            xpFill = fillRt.GetComponent<Image>();
            fillRt.anchorMin = Vector2.zero; fillRt.anchorMax = new Vector2(0f, 1f);
            xpText = MenuStyle.Label(bg, "", 11, Color.white, new Color(0, 0, 0, .8f), true);
            var xrt = xpText.rectTransform; xrt.anchorMin = Vector2.zero; xrt.anchorMax = Vector2.one; xrt.offsetMin = xrt.offsetMax = Vector2.zero;

            // Aviso del reto (arriba, centrado): cinta morada.
            var b = MenuStyle.Image("ChallengeBanner", hud.transform, MenuStyle.Ribbon(MenuStyle.Purple, MenuStyle.PurpleDark), Color.white);
            var brt = b.rectTransform; brt.anchorMin = brt.anchorMax = brt.pivot = new Vector2(.5f, 1f);
            brt.anchoredPosition = new Vector2(0f, -60f); brt.sizeDelta = new Vector2(700f, 62f);
            bannerText = MenuStyle.Label(b.transform, "", 19, MenuStyle.Cream, MenuStyle.PurpleDark, true);
            var trt = bannerText.rectTransform; trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one; trt.offsetMin = new Vector2(40, 4); trt.offsetMax = new Vector2(-40, 0);
            banner = b.gameObject;
            banner.SetActive(false);
        }

        void RefreshHud()
        {
            if (player == null || levelText == null) return;
            levelText.text = $"NIVEL {player.Level}";
            threatText.text = $"Amenaza Nv {ThreatLevel}";
            threatText.color = LevelStats.LevelColor(ThreatLevel);
            if (player.IsMax)
            {
                xpFill.rectTransform.anchorMax = Vector2.one;
                xpText.text = "NIVEL MÁXIMO";
            }
            else
            {
                float k = player.KillProgress / (float)LevelStats.KillsPerPlayerLevel;
                xpFill.rectTransform.anchorMax = new Vector2(k, 1f);
                xpText.text = $"Victorias {player.KillProgress}/{LevelStats.KillsPerPlayerLevel} para Nivel {player.Level + 1}";
            }
        }

        static Image Img(string name, Transform parent, Color c)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var i = go.GetComponent<Image>(); i.color = c; i.raycastTarget = false;
            return i;
        }

        static void Place(RectTransform rt, Vector2 anchor, Vector2 pos, Vector2 size, Vector2? pivot = null)
        {
            rt.anchorMin = rt.anchorMax = anchor; rt.pivot = pivot ?? anchor;
            rt.anchoredPosition = pos; rt.sizeDelta = size;
        }
    }
}
