using System.Collections.Generic;
using UnityEngine;

namespace MageHero
{
    /// Física común de TODOS los puentes y muelles (Otoño, Desierto, Primavera y el fondo del menú), aplicada al cargar
    /// cada escena desde BridgeDresser, sin tocar las escenas. Antes cada puente era distinto:
    ///  · El tablero era solo visual y se caminaba sobre el terreno de debajo: si el terreno quedaba más bajo,
    ///    el mago se hundía en la madera y podía colarse al cauce, donde quedaba atrapado.
    ///  · Las rampas de los extremos que flotaban se habían puesto a mano solo en Otoño y Desierto.
    /// Ahora cada puente recibe lo mismo:
    ///  1) Pasarela: suelo firme justo a la altura del tablero (capa Environment).
    ///  2) Barandas invisibles a los lados (solo puentes), un poco más largas que el tablero para no caer al río
    ///     por las esquinas; siguen en su sitio aunque el Gran Cero derribe el puente.
    ///  3) Rampas de tablones en los extremos que quedan en el aire (máx. 22°), con su colisión.
    public static class BridgeKit
    {
        const float RampMaxAngle = 22f, GuardHeight = 1.3f, GuardThickness = 0.25f, GuardOverhang = 2.2f;

        /// Nombres de las rampas antiguas hechas a mano (se sustituyen por las automáticas).
        static bool IsLegacyRamp(string n) => n.StartsWith("BridgeDeck_Rampa") || n.StartsWith("PierDeck_Rampa");

        public static void Apply(IList<Transform> decks)
        {
            if (decks == null || decks.Count == 0) return;
            RemoveLegacyRamps(decks);
            Physics.SyncTransforms();                                         // medir el suelo con la escena recién cargada
            foreach (var d in decks) if (d != null) Build(d);
        }

        static void RemoveLegacyRamps(IList<Transform> decks)
        {
            var parents = new HashSet<Transform>();
            foreach (var d in decks) if (d != null && d.parent != null) parents.Add(d.parent);
            foreach (var p in parents)
                for (int i = p.childCount - 1; i >= 0; i--)
                {
                    var c = p.GetChild(i);
                    if (!IsLegacyRamp(c.name)) continue;
                    c.gameObject.SetActive(false);
                    Object.Destroy(c.gameObject);
                }
        }

        static void Build(Transform deck)
        {
            if (deck.Find("KitPuente") != null || (deck.parent != null && deck.parent.Find(deck.name + "_Kit") != null)) return;
            bool pier = deck.name == "PierDeck";
            Vector3 sc = deck.lossyScale;
            bool alongZ = sc.z >= sc.x;
            float len = alongZ ? sc.z : sc.x, wid = alongZ ? sc.x : sc.z;
            Vector3 axis = alongZ ? deck.forward : deck.right; axis.y = 0f; axis.Normalize();
            Vector3 side = Vector3.Cross(Vector3.up, axis);
            float top = deck.position.y + sc.y * 0.5f;
            Vector3 center = new Vector3(deck.position.x, top, deck.position.z);

            var kit = new GameObject(deck.name + "_Kit").transform;
            kit.SetPositionAndRotation(center, Quaternion.LookRotation(axis, Vector3.up));
            kit.SetParent(deck.parent, true);

            int env = GameLayers.Exists(GameLayers.Environment) ? LayerMask.NameToLayer(GameLayers.Environment) : 0;
            int obs = GameLayers.Exists(GameLayers.Obstacles) ? LayerMask.NameToLayer(GameLayers.Obstacles) : 0;

            // 1) Pasarela: la cara de arriba coincide con la del tablero.
            Box(kit, "Pasarela", new Vector3(0f, -0.15f, 0f), Quaternion.identity, new Vector3(wid, 0.3f, len), env);

            // 2) Barandas invisibles (los muelles no las llevan: no cruzan el río).
            if (!pier)
                foreach (float s in new[] { -1f, 1f })
                    Box(kit, "BarandaInvisible", new Vector3(s * (wid * 0.5f + GuardThickness * 0.5f - 0.05f), GuardHeight * 0.5f, 0f),
                        Quaternion.identity, new Vector3(GuardThickness, GuardHeight, len + GuardOverhang * 2f), obs);

            // 3) Rampas en los extremos que quedan en el aire.
            Material wood = RampMaterial(deck);
            foreach (float e in new[] { -1f, 1f })
                Ramp(kit, deck, center + axis * (e * len * 0.5f), axis * e, side, wid, top, wood, env);
        }

        static void Ramp(Transform kit, Transform deck, Vector3 end, Vector3 outward, Vector3 side, float wid, float top, Material wood, int layer)
        {
            if (!GroundBelow(end + outward * 0.6f, top, kit, deck, out float groundY)) return;
            float rise = top - groundY;
            if (rise < 0.12f || rise > 2.6f) return;                         // a ras del suelo o sobre el agua: sin rampa
            float tan = Mathf.Tan(RampMaxAngle * Mathf.Deg2Rad);
            float run = rise / tan;
            // El suelo también sube o baja: se vuelve a medir donde acabaría la rampa.
            if (GroundBelow(end + outward * run, top, kit, deck, out float g2)) { rise = Mathf.Clamp(top - g2, 0.05f, 2.6f); run = Mathf.Max(0.6f, rise / tan); }

            Vector3 a = end, b = end + outward * run + Vector3.down * rise;
            Vector3 dir = b - a; float hyp = dir.magnitude;
            Vector3 fwd = dir / hyp;
            Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;
            Vector3 up = Vector3.Cross(fwd, right).normalized;               // perpendicular a la rampa, hacia arriba
            Quaternion rot = Quaternion.LookRotation(fwd, up);

            var ramp = new GameObject("Rampa").transform;
            ramp.SetParent(kit, true);
            ramp.SetPositionAndRotation((a + b) * 0.5f, rot);
            var col = ramp.gameObject.AddComponent<BoxCollider>();
            col.size = new Vector3(wid * 0.92f, 0.2f, hyp + 0.3f);
            col.center = new Vector3(0f, -0.1f, 0f);
            ramp.gameObject.layer = layer;

            // Tablones visibles a lo largo de la rampa.
            int n = Mathf.Max(2, Mathf.CeilToInt(hyp / 0.5f));
            for (int i = 0; i < n; i++)
            {
                var p = GameObject.CreatePrimitive(PrimitiveType.Cube);
                Object.Destroy(p.GetComponent<Collider>());
                p.name = "TablonRampa";
                p.transform.SetParent(ramp, false);
                float z = -hyp * 0.5f + hyp * (i + 0.5f) / n;
                p.transform.localPosition = new Vector3(Random.Range(-0.04f, 0.04f), -0.04f, z);
                p.transform.localRotation = Quaternion.Euler(0f, Random.Range(-2f, 2f), 0f);
                p.transform.localScale = new Vector3(wid * Random.Range(0.82f, 0.9f), 0.08f, hyp / n - 0.05f);
                if (wood != null) p.GetComponent<Renderer>().sharedMaterial = wood;
            }
        }

        /// Altura del suelo (terreno u objetos de Environment) bajo 'p', ignorando el puente y su kit.
        static bool GroundBelow(Vector3 p, float top, Transform kit, Transform deck, out float y)
        {
            y = 0f;
            int mask = GameLayers.Exists(GameLayers.Environment) ? GameLayers.Mask(GameLayers.Environment) : Physics.DefaultRaycastLayers;
            int water = GameLayers.Exists(GameLayers.Water) ? GameLayers.Mask(GameLayers.Water) : 0;
            var hits = Physics.RaycastAll(new Vector3(p.x, top + 3f, p.z), Vector3.down, 12f, mask | water, QueryTriggerInteraction.Collide);
            System.Array.Sort(hits, (h1, h2) => h1.distance.CompareTo(h2.distance));
            foreach (var h in hits)
            {
                var t = h.collider.transform;
                if (t.IsChildOf(kit) || t == deck || (deck.parent != null && t.parent == deck.parent && t.name.StartsWith("Bridge"))) continue;
                if (((1 << t.gameObject.layer) & water) != 0) return false;   // agua: no se apoya una rampa ahí
                y = h.point.y;
                return true;
            }
            return false;
        }

        static Material RampMaterial(Transform deck)
        {
            // La madera del tablero vestido (BridgeDresser) o, si no, la del cubo original.
            var dressed = deck.parent != null ? deck.parent.Find(deck.name + "_Tablones") : null;
            var r = dressed != null ? dressed.GetComponentInChildren<Renderer>() : null;
            if (r == null) r = deck.GetComponent<Renderer>();
            return r != null ? r.sharedMaterial : null;
        }

        static void Box(Transform parent, string name, Vector3 localPos, Quaternion localRot, Vector3 size, int layer)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot;
            go.AddComponent<BoxCollider>().size = size;
            go.layer = layer;
        }
    }
}
