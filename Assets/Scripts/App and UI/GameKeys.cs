using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DeliveryRouting
{
    /// <summary>
    /// Key reads for the game controls. While a text box is being typed in (the assistant's question box),
    /// every game key reads as not pressed, so typing a question does not drive the van, move the camera or
    /// start a run. Use these instead of Input.GetKeyDown and Input.GetKey.
    /// </summary>
    public static class GameKeys
    {
        /// <summary>True while an input field has keyboard focus and is being edited.</summary>
        public static bool TypingInTextBox()
        {
            var selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            if (selected == null) return false;
            var field = selected.GetComponent<InputField>();
            return field != null && field.isFocused;
        }

        /// <summary>True on the frame the key goes down, unless the player is typing in a text box.</summary>
        public static bool Down(KeyCode key) => !TypingInTextBox() && Input.GetKeyDown(key);

        /// <summary>True while the key is held, unless the player is typing in a text box.</summary>
        public static bool Held(KeyCode key) => !TypingInTextBox() && Input.GetKey(key);
    }
}
