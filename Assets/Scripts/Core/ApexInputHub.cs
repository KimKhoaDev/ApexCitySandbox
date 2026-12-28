using UnityEngine;
using UnityEngine.InputSystem;

namespace ApexCity.Core
{
    public struct InputFrame
    {
        public Vector2 Move;
        public Vector2 Look;
        public float Throttle;
        public float Brake;
        public float Steer;
        public bool Jump;
        public bool JumpPressed;
        public bool SprintOrBoost;
        public bool HandbrakeOrDescend;
        public bool InteractPressed;
        public bool PrimaryAction;
        public bool PrimaryActionPressed;
        public bool SecondaryAction;
        public bool SecondaryActionPressed;
        public bool SpecialActionPressed;
        public bool RadialWheelHeld;
        public bool ToggleVisorPressed;
        public bool ToggleProfilerPressed;
        public bool SpawnVehiclePressed;
    }

    /// <summary>
    /// Unified Unity Input System hub supporting Keyboard/Mouse, Gamepad,
    /// and customizable Android Touch + Gyro virtual inputs with zero GC allocations.
    /// </summary>
    public sealed class ApexInputHub : MonoBehaviour
    {
        public static ApexInputHub Instance { get; private set; }

        [Header("Sensitivity & Gyro")]
        [SerializeField] private float mouseSensitivity = 0.14f;
        [SerializeField] private float gamepadLookSensitivity = 120f;
        [SerializeField] private bool enableGyroSteering = false;
        [SerializeField] private float gyroSteerGain = 2.2f;

        [Header("Radial Wheel Slow-Mo")]
        [SerializeField] private float slowMoTimeScale = 0.15f;

        public InputFrame Current => _current;
        public bool IsMobileTouchMode { get; private set; }
        public bool GyroSteeringEnabled
        {
            get => enableGyroSteering;
            set => enableGyroSteering = value;
        }

        private InputFrame _current;
        private InputFrame _virtualTouch;
        private bool _radialActive;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
            IsMobileTouchMode = Application.isMobilePlatform;
        }

        private void Update()
        {
            PollHardwareInputs();
            MergeVirtualTouchInputs();
            UpdateSlowMotion(_current.RadialWheelHeld);
            ResetVirtualOneShots();
        }

        private void PollHardwareInputs()
        {
            _current = default;

            var kb = Keyboard.current;
            var mouse = Mouse.current;
            var pad = Gamepad.current;

            if (kb != null)
            {
                float x = (kb.dKey.isPressed || kb.rightArrowKey.isPressed ? 1f : 0f)
                        - (kb.aKey.isPressed || kb.leftArrowKey.isPressed ? 1f : 0f);
                float y = (kb.wKey.isPressed || kb.upArrowKey.isPressed ? 1f : 0f)
                        - (kb.sKey.isPressed || kb.downArrowKey.isPressed ? 1f : 0f);

                _current.Move = Vector2.ClampMagnitude(new Vector2(x, y), 1f);
                _current.Steer = x;
                _current.Throttle = kb.wKey.isPressed || kb.upArrowKey.isPressed ? 1f : 0f;
                _current.Brake = kb.sKey.isPressed || kb.downArrowKey.isPressed ? 1f : 0f;

                _current.Jump = kb.spaceKey.isPressed;
                _current.JumpPressed = kb.spaceKey.wasPressedThisFrame;
                _current.SprintOrBoost = kb.leftShiftKey.isPressed;
                _current.HandbrakeOrDescend = kb.leftCtrlKey.isPressed || kb.cKey.isPressed;
                _current.InteractPressed = kb.fKey.wasPressedThisFrame || kb.eKey.wasPressedThisFrame;
                _current.SpecialActionPressed = kb.qKey.wasPressedThisFrame;
                _current.RadialWheelHeld = kb.tabKey.isPressed;
                _current.ToggleVisorPressed = kb.vKey.wasPressedThisFrame;
                _current.ToggleProfilerPressed = kb.f3Key.wasPressedThisFrame;
                _current.SpawnVehiclePressed = kb.gKey.wasPressedThisFrame;
            }

            if (mouse != null)
            {
                if (!_current.RadialWheelHeld)
                {
                    _current.Look += mouse.delta.ReadValue() * mouseSensitivity;
                }
                _current.PrimaryAction |= mouse.leftButton.isPressed;
                _current.PrimaryActionPressed |= mouse.leftButton.wasPressedThisFrame;
                _current.SecondaryAction |= mouse.rightButton.isPressed;
                _current.SecondaryActionPressed |= mouse.rightButton.wasPressedThisFrame;
            }

            if (pad != null)
            {
                Vector2 stickL = pad.leftStick.ReadValue();
                if (stickL.sqrMagnitude > 0.02f)
                {
                    _current.Move = stickL;
                    _current.Steer = stickL.x;
                }
                Vector2 stickR = pad.rightStick.ReadValue();
                if (stickR.sqrMagnitude > 0.02f)
                {
                    _current.Look += stickR * (gamepadLookSensitivity * Time.unscaledDeltaTime);
                }

                float rt = pad.rightTrigger.ReadValue();
                float lt = pad.leftTrigger.ReadValue();
                if (rt > 0.05f) _current.Throttle = Mathf.Max(_current.Throttle, rt);
                if (lt > 0.05f) _current.Brake = Mathf.Max(_current.Brake, lt);

                _current.Jump |= pad.buttonSouth.isPressed;
                _current.JumpPressed |= pad.buttonSouth.wasPressedThisFrame;
                _current.SprintOrBoost |= pad.leftStickButton.isPressed || pad.buttonEast.isPressed;
                _current.HandbrakeOrDescend |= pad.buttonWest.isPressed;
                _current.InteractPressed |= pad.buttonNorth.wasPressedThisFrame;
                _current.PrimaryAction |= pad.rightShoulder.isPressed;
                _current.PrimaryActionPressed |= pad.rightShoulder.wasPressedThisFrame;
                _current.SecondaryAction |= pad.leftShoulder.isPressed;
                _current.SecondaryActionPressed |= pad.leftShoulder.wasPressedThisFrame;
                _current.RadialWheelHeld |= pad.dpad.down.isPressed;
            }

            if (enableGyroSteering && Accelerometer.current != null)
            {
                if (!Accelerometer.current.enabled) InputSystem.EnableDevice(Accelerometer.current);
                float tilt = Accelerometer.current.acceleration.ReadValue().x * gyroSteerGain;
                _current.Steer = Mathf.Clamp(tilt, -1f, 1f);
            }
        }

        private void MergeVirtualTouchInputs()
        {
            if (_virtualTouch.Move.sqrMagnitude > 0.01f) _current.Move = _virtualTouch.Move;
            if (Mathf.Abs(_virtualTouch.Steer) > 0.01f) _current.Steer = _virtualTouch.Steer;
            if (_virtualTouch.Throttle > 0.01f) _current.Throttle = _virtualTouch.Throttle;
            if (_virtualTouch.Brake > 0.01f) _current.Brake = _virtualTouch.Brake;
            if (_virtualTouch.Look.sqrMagnitude > 0.0001f) _current.Look += _virtualTouch.Look;

            _current.Jump |= _virtualTouch.Jump;
            _current.JumpPressed |= _virtualTouch.JumpPressed;
            _current.SprintOrBoost |= _virtualTouch.SprintOrBoost;
            _current.HandbrakeOrDescend |= _virtualTouch.HandbrakeOrDescend;
            _current.InteractPressed |= _virtualTouch.InteractPressed;
            _current.PrimaryAction |= _virtualTouch.PrimaryAction;
            _current.PrimaryActionPressed |= _virtualTouch.PrimaryActionPressed;
            _current.SecondaryAction |= _virtualTouch.SecondaryAction;
            _current.SecondaryActionPressed |= _virtualTouch.SecondaryActionPressed;
            _current.SpecialActionPressed |= _virtualTouch.SpecialActionPressed;
            _current.RadialWheelHeld |= _virtualTouch.RadialWheelHeld;
        }

        private void ResetVirtualOneShots()
        {
            _virtualTouch.JumpPressed = false;
            _virtualTouch.InteractPressed = false;
            _virtualTouch.PrimaryActionPressed = false;
            _virtualTouch.SecondaryActionPressed = false;
            _virtualTouch.SpecialActionPressed = false;
            _virtualTouch.Look = Vector2.zero;
        }

        private void UpdateSlowMotion(bool holdRadial)
        {
            if (holdRadial != _radialActive)
            {
                _radialActive = holdRadial;
                Time.timeScale = _radialActive ? slowMoTimeScale : 1f;
                Time.fixedDeltaTime = 0.02f * Time.timeScale;
            }
        }

        // Virtual touch hooks invoked by ApexHUDController for Android touch controls
        public void SetVirtualMove(Vector2 move) => _virtualTouch.Move = Vector2.ClampMagnitude(move, 1f);
        public void SetVirtualSteer(float steer) => _virtualTouch.Steer = Mathf.Clamp(steer, -1f, 1f);
        public void SetVirtualThrottle(float v) => _virtualTouch.Throttle = Mathf.Clamp01(v);
        public void SetVirtualBrake(float v) => _virtualTouch.Brake = Mathf.Clamp01(v);
        public void AddVirtualLook(Vector2 delta) => _virtualTouch.Look += delta;
        public void SetVirtualJump(bool held, bool pressed) { _virtualTouch.Jump = held; if (pressed) _virtualTouch.JumpPressed = true; }
        public void SetVirtualBoost(bool held) => _virtualTouch.SprintOrBoost = held;
        public void SetVirtualPrimary(bool held, bool pressed) { _virtualTouch.PrimaryAction = held; if (pressed) _virtualTouch.PrimaryActionPressed = true; }
        public void SetVirtualSecondary(bool held, bool pressed) { _virtualTouch.SecondaryAction = held; if (pressed) _virtualTouch.SecondaryActionPressed = true; }
        public void TriggerVirtualInteract() => _virtualTouch.InteractPressed = true;
        public void TriggerVirtualSpecial() => _virtualTouch.SpecialActionPressed = true;
        public void SetVirtualRadial(bool held) => _virtualTouch.RadialWheelHeld = held;
    }
}
