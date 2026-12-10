using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// The one list of car paint colours, used by the traffic cars (TrafficSpawner) and the car garage scene.
    /// Paint is applied with a MaterialPropertyBlock, so no new material files are made for each colour.
    /// Only the body paint changes: material slots called "Body_...". Glass, lights and wheels keep their own materials.
    /// </summary>
    public static class CarPalette
    {
        // Natural car colours. Repeats make a colour more common, roughly as on real roads.
        public static readonly Color[] Colours =
        {
            new Color(0.93f, 0.91f, 0.84f), new Color(0.93f, 0.91f, 0.84f), new Color(0.93f, 0.91f, 0.84f),   // cream white
            new Color(0.95f, 0.92f, 0.78f), new Color(0.95f, 0.92f, 0.78f),                                       // creamier white (ivory)
            new Color(0.55f, 0.56f, 0.58f), new Color(0.55f, 0.56f, 0.58f),                                       // grey
            new Color(0.70f, 0.71f, 0.72f),                                                                       // silver
            new Color(0.10f, 0.10f, 0.11f), new Color(0.10f, 0.10f, 0.11f),                                       // black (softer than pure black)
            new Color(0.62f, 0.10f, 0.09f),                                                                       // red
            new Color(0.10f, 0.17f, 0.33f),                                                                       // dark blue
            new Color(0.14f, 0.24f, 0.18f),                                                                       // dark green
            new Color(0.62f, 0.57f, 0.47f),                                                                       // beige
        };

        /// <summary>Sets the body paint of one car model to 'colour' (only the Body_ slots).</summary>
        public static void Paint(GameObject model, Color colour)
        {
            var block = new MaterialPropertyBlock();
            foreach (var part in model.GetComponentsInChildren<Renderer>())
            {
                var slots = part.sharedMaterials;
                for (int slot = 0; slot < slots.Length; slot++)
                {
                    if (slots[slot] == null || !slots[slot].name.StartsWith("Body_")) continue;
                    part.GetPropertyBlock(block, slot);
                    block.SetColor("_BaseColor", colour);
                    part.SetPropertyBlock(block, slot);
                }
            }
        }
    }
}
