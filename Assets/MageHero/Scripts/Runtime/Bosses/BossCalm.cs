using UnityEngine;

namespace MageHero
{
    /// Tregua de los jefes: al revivir al mago, ningún jefe (Gólem, dragones, Elemental de Obsidiana) empieza
    /// ataques nuevos durante unos segundos, para que el mago pueda alejarse y no muera otra vez enseguida.
    public static class BossCalm
    {
        static float until;

        public static bool Active => Time.time < until;

        public static void Begin(float seconds) => until = Mathf.Max(until, Time.time + seconds);

        public static void Clear() => until = 0f;
    }
}
