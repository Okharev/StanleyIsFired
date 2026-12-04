using UnityEngine;
using UnityEngine.InputSystem;

public class CameraRotate : MonoBehaviour
{
    public Vector2 _inputMouse;
    public float _speedFactor;

    // Update is called once per frame
    void Update()
    {
        MouseLook();
    }

    public void OnMouseLook(InputAction.CallbackContext context)
    {
        _inputMouse = context.ReadValue<Vector2>();
    }

    private void MouseLook()
    {
        Vector3 _looking = new Vector3(_inputMouse.x, 0.0f, _inputMouse.y);

        float _speed = _speedFactor * Time.unscaledDeltaTime; // Use of unscaled delta time to not be affected by slow motion

        transform.Rotate(_looking * _speed, Space.World);
    }


}
