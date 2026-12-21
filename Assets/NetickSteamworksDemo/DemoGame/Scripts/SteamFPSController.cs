using UnityEngine;
using UnityEngine.InputSystem;
using Netick;
using Netick.Unity;

namespace Netick.Examples.Steam
{
    public struct SteamFPSInput : INetworkInput
    {
        public Vector2 YawPitch;
        public Vector2 Movement;
        public bool SprintInput;
        public bool ShootInput;
    }
    public class SteamFPSController : NetworkBehaviour
    {
        [SerializeField] private float  _movementSpeed = 2.5f;
        [SerializeField] private float  _sprintMultiplier = 1.65f;
        [SerializeField] private float  _movementAcceleration = 35;
        [SerializeField] private float _sensitivityX = 1.6f;
        [SerializeField] private float _sensitivityY = -1f;
        [SerializeField] private float _ShootForce = 10f;
        [SerializeField] private Transform _cameraParent;
        [SerializeField] private GameObject _ballPrefab;
        private CharacterController _CC;
        private Vector2 _camAngles;
        private bool cursorLocked;

        private bool IsPeer => Sandbox.StartMode == NetworkStartMode.Peer;
        private bool HasLocalControls => IsPeer ? IsStateOwner : IsInputOwner;

        [Networked] public ulong SteamID { get; set; }
        [Networked, Smooth] public Vector2 YawPitch { get; set; }
        [Networked(relevancy: Relevancy.InputOwner)] private Vector3 Velocity { get; set; }

        public override void NetworkStart()
        {
            _CC = GetComponent<CharacterController>();
            if (HasLocalControls)
            {
                var cam = Sandbox.FindObjectOfType<Camera>();
                if (cam != null)
                {
                    cam.transform.SetParent(_cameraParent, false);
                    cam.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
                }

                _camAngles = YawPitch;
                SetCursorLocked(true);
            }

            if (IsStateOwner)
                SteamID = IsPeer ? Sandbox.Identity : Sandbox.IdentityOf(InputOwner);
        }

        private void SetCursorLocked(bool locked)
        {
            cursorLocked = locked;
            Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !locked;
        }

        public override void NetworkUpdate()
        {
            if (!HasLocalControls || !Sandbox.InputEnabled)
                return;

            var keyboard = Keyboard.current;
            var mouse = Mouse.current;
            if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame)
                SetCursorLocked(!cursorLocked);

            var input = Sandbox.GetInput<SteamFPSInput>();
            input.Movement = Vector2.zero;
            input.SprintInput = false;
            if (keyboard != null)
            {
                input.Movement.x = Axis(keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed,
                    keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed);
                input.Movement.y = Axis(keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed,
                    keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed);
                input.SprintInput = keyboard.leftShiftKey.isPressed;
            }

            if (mouse != null && cursorLocked)
            {
                var delta = mouse.delta.ReadValue() * 0.1f;
                _camAngles = ClampAngles(_camAngles.x + delta.x * _sensitivityX, _camAngles.y + delta.y * _sensitivityY);
                input.ShootInput |= mouse.leftButton.wasPressedThisFrame;
            }

            input.YawPitch = _camAngles;
            Sandbox.SetInput(input);
        }

        private static int Axis(bool positive, bool negative) => (positive ? 1 : 0) - (negative ? 1 : 0);

        public override void NetworkFixedUpdate()
        {
            if (!FetchInput(out SteamFPSInput input, out bool duplicated))
                return;

            YawPitch = ClampAngles(input.YawPitch.x, input.YawPitch.y);
            ApplyRotations(YawPitch);

            var move = Vector2.ClampMagnitude(input.Movement, 1f);
            var targetMovement = transform.TransformDirection(new Vector3(move.x, 0, move.y))
                * _movementSpeed * (input.SprintInput ? _sprintMultiplier : 1f);
            Velocity = Vector3.MoveTowards(Velocity, targetMovement, Sandbox.FixedDeltaTime * _movementAcceleration);
            _CC.Move((Velocity + 15f * Vector3.down) * Sandbox.FixedDeltaTime);

            if (IsStateOwner && input.ShootInput && !duplicated
                && Sandbox.ObjectCount < Sandbox.Config.MaxObjects - Sandbox.Config.MaxPlayers)
            {
                Vector3 direction = Quaternion.Euler(YawPitch.y, YawPitch.x, 0) * Vector3.forward;
                var ball = Sandbox.NetworkInstantiate(_ballPrefab, transform.position + Vector3.up + direction, Quaternion.identity);
                ball.GetComponent<Rigidbody>().AddForce(direction * _ShootForce, ForceMode.Impulse);
            }
        }

        public override void NetcodeIntoGameEngine()
        {
            ApplyRotations(YawPitch);
        }

        public override void NetworkRender()
        {
            ApplyRotations(HasLocalControls ? _camAngles : YawPitch);
        }

        private void ApplyRotations(Vector2 camAngles)
        {
            transform.rotation = Quaternion.Euler(0, camAngles.x, 0);
            _cameraParent.localEulerAngles = new Vector3(camAngles.y, 0, 0);
        }

        private static Vector2 ClampAngles(float yaw, float pitch)
        {
            return new Vector2(ClampAngle(yaw, -360, 360), ClampAngle(pitch, -80, 80));
        }

        private static float ClampAngle(float angle, float min, float max)
        {
            if (angle < -360F)
                angle += 360F;
            if (angle > 360F)
                angle -= 360F;
            return Mathf.Clamp(angle, min, max);
        }
    }
}
