using UnityEngine;

namespace MageHero
{
    /// Hace que el objeto mire siempre a la cámara principal (etiquetas de ejercicio sobre los enemigos).
    /// Vive en su propio archivo para que Unity pueda guardarlo en las escenas
    /// (antes estaba dentro de UIText.cs y Unity lo quitaba al cargar: "references runtime script in scene file").
    public class Billboard : MonoBehaviour
    {
        Canvas canvas;
        bool enemyLabel, wasHidden;

        void Start()
        {
            // Carteles de los enemigos (ejercicio, "Nv"): se ocultan durante las cinemáticas.
            var hs = GetComponentInParent<HealthSystem>();
            enemyLabel = hs != null && hs.team == Team.Enemy;
            canvas = GetComponent<Canvas>();
        }

        void LateUpdate()
        {
            var c = Camera.main;
            if (c != null) transform.rotation = c.transform.rotation;
            if (!enemyLabel || canvas == null) return;
            bool hide = WorldHealthBar3D.HideWorldLabels;
            if (hide) { if (canvas.enabled) { canvas.enabled = false; wasHidden = true; } }
            else if (wasHidden) { canvas.enabled = true; wasHidden = false; }
        }

        /// Vuelve a poner Billboard en las etiquetas del mundo que lo perdieron (escenas guardadas con la versión antigua).
        public static int RestoreOnWorldLabels()
        {
            int n = 0;
            foreach (var canvas in Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (canvas.renderMode != RenderMode.WorldSpace || !canvas.name.StartsWith("Label_")) continue;
                // El símbolo de la barriga ("Label_+", "Label_×"...) va pegado al cuerpo y no debe girar.
                if (canvas.name.Length <= "Label_".Length + 1) continue;
                if (canvas.GetComponent<Billboard>() != null) continue;
                canvas.gameObject.AddComponent<Billboard>();
                n++;
            }
            return n;
        }
    }
}
