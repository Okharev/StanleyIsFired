using UnityEngine;
using UnityEngine.InputSystem;

public class CameraRotate : MonoBehaviour
{
    public Transform _player;
    private Vector2 _inputMouse;
    private float _inputX;
    private float _inputY;
    public float _sensibiltyX;
    public float _sensibiltyY;    
    private float _cameraVerticalRotation;

    private void Start()
    {
        Cursor.lockState = CursorLockMode.Locked;
    }
    // Update is called once per frame
    void Update()
    {
        MouseLook();
    }

    public void OnMouseLook(InputAction.CallbackContext context)
    {
        _inputMouse = context.ReadValue<Vector2>();
        _inputX = _inputMouse.x;
        _inputY = _inputMouse.y;
    }

    private void MouseLook()
    {
        _cameraVerticalRotation = Mathf.Clamp(_cameraVerticalRotation - _inputY * Time.unscaledDeltaTime * _sensibiltyY, -90f, 90f);
        transform.localRotation = Quaternion.Euler(_cameraVerticalRotation, 0f, 0f);
        _player.Rotate(0.0f,_inputX*_sensibiltyX*Time.unscaledDeltaTime, 0.0f);
    }
}
