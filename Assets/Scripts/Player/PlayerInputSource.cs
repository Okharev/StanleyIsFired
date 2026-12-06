using UnityEngine;
using UnityEngine.InputSystem;

namespace Player
{
    public struct PlayerInputFrame
    {
        public Vector2 Move;
        public Vector2 LookDelta;
        public bool JumpPressed;
        public bool SprintHeld;
        public bool GrabPressed;
        public bool ThrowHeld;

        /// <summary>0 = none, 1..3 = weapon slot keys.</summary>
        public int SlotPressed;
        public bool HolsterPressed;

        public bool PrimaryPressed;
        public bool PrimaryHeld;
        public bool PrimaryReleased;

        public bool SecondaryPressed;
        public bool SecondaryHeld;
        public bool SecondaryReleased;
    }

    [DefaultExecutionOrder(-100)]
    public sealed class PlayerInputSource : MonoBehaviour
    {
        [SerializeField] private float _mouseSensitivity = 0.14f;
        [SerializeField] private bool _lockCursorOnStart = true;

        public PlayerInputFrame Current { get; private set; }
        public bool CursorLocked { get; private set; }

        private void Start()
        {
            if (_lockCursorOnStart) SetCursorLock(true);
        }

        private void Update()
        {
            if (WasEscapePressed())
                SetCursorLock(!CursorLocked);

            // Re-lock cursor on click when unlocked
            if (!CursorLocked)
            {
                if (WasPrimaryPressedRaw()) SetCursorLock(true);
                Current = default;
                return;
            }

            Current = ReadFrame();
        }

        public void SetCursorLock(bool locked)
        {
            CursorLocked = locked;
            Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !locked;
        }

        private PlayerInputFrame ReadFrame()
        {
            var frame = new PlayerInputFrame();

#if ENABLE_INPUT_SYSTEM
            Keyboard kb = Keyboard.current;
            Mouse mouse = Mouse.current;

            if (kb != null)
            {
                float x = (kb.dKey.isPressed ? 1f : 0f) - (kb.aKey.isPressed ? 1f : 0f);
                float y = (kb.wKey.isPressed ? 1f : 0f) - (kb.sKey.isPressed ? 1f : 0f);
                frame.Move = Vector2.ClampMagnitude(new Vector2(x, y), 1f);
                frame.JumpPressed = kb.spaceKey.wasPressedThisFrame;
                frame.SprintHeld = kb.leftShiftKey.isPressed;
                frame.GrabPressed = kb.eKey.wasPressedThisFrame;
                frame.ThrowHeld = kb.fKey.isPressed;

                if (kb.digit1Key.wasPressedThisFrame) frame.SlotPressed = 1;
                else if (kb.digit2Key.wasPressedThisFrame) frame.SlotPressed = 2;
                else if (kb.digit3Key.wasPressedThisFrame) frame.SlotPressed = 3;

                frame.HolsterPressed = kb.qKey.wasPressedThisFrame || kb.digit0Key.wasPressedThisFrame;
            }

            if (mouse != null)
            {
                frame.LookDelta = mouse.delta.ReadValue() * _mouseSensitivity;
                frame.PrimaryPressed = mouse.leftButton.wasPressedThisFrame;
                frame.PrimaryHeld = mouse.leftButton.isPressed;
                frame.PrimaryReleased = mouse.leftButton.wasReleasedThisFrame;

                frame.SecondaryPressed = mouse.rightButton.wasPressedThisFrame;
                frame.SecondaryHeld = mouse.rightButton.isPressed;
                frame.SecondaryReleased = mouse.rightButton.wasReleasedThisFrame;
            }
#else
            frame.Move = Vector2.ClampMagnitude(new Vector2(Input.GetAxisRaw("Horizontal"), Input.GetAxisRaw("Vertical")), 1f);
            frame.LookDelta = new Vector2(Input.GetAxisRaw("Mouse X"), Input.GetAxisRaw("Mouse Y")) * (_mouseSensitivity * 14f);
            frame.JumpPressed = Input.GetKeyDown(KeyCode.Space);
            frame.SprintHeld = Input.GetKey(KeyCode.LeftShift);
            frame.GrabPressed = Input.GetKeyDown(KeyCode.E);
            frame.ThrowHeld = Input.GetKey(KeyCode.F);

            if (Input.GetKeyDown(KeyCode.Alpha1)) frame.SlotPressed = 1;
            else if (Input.GetKeyDown(KeyCode.Alpha2)) frame.SlotPressed = 2;
            else if (Input.GetKeyDown(KeyCode.Alpha3)) frame.SlotPressed = 3;

            frame.HolsterPressed = Input.GetKeyDown(KeyCode.Q) || Input.GetKeyDown(KeyCode.Alpha0);

            frame.PrimaryPressed = Input.GetMouseButtonDown(0);
            frame.PrimaryHeld = Input.GetMouseButton(0);
            frame.PrimaryReleased = Input.GetMouseButtonUp(0);

            frame.SecondaryPressed = Input.GetMouseButtonDown(1);
            frame.SecondaryHeld = Input.GetMouseButton(1);
            frame.SecondaryReleased = Input.GetMouseButtonUp(1);
#endif
            return frame;
        }

        private static bool WasEscapePressed()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.Escape);
#endif
        }

        private static bool WasPrimaryPressedRaw()
        {
#if ENABLE_INPUT_SYSTEM
            return Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame;
#else
            return Input.GetMouseButtonDown(0);
#endif
        }
    }
}