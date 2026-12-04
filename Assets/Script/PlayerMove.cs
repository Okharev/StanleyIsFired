using UnityEngine;
using UnityEngine.InputSystem;
using static UnityEngine.EventSystems.StandaloneInputModule;

public class PlayerMove : MonoBehaviour
{
    private Vector2 _inputMove;
    private Vector2 _inputMouse;
    public float _speedFactor;

    // Update is called once per frame
    void Update()
    {

        Movement();
    }

    public void OnPlayerMove(InputAction.CallbackContext context)
    {
        _inputMove = context.ReadValue<Vector2>();
    }

    public void OnMouseLook(InputAction.CallbackContext context)
    {
        _inputMouse = context.ReadValue<Vector2>();
    }

    private void Movement()
    {
        Vector3 _movement = new Vector3(_inputMove.x, 0.0f, _inputMove.y);

        float _speed = _speedFactor * Time.unscaledDeltaTime; // Use of unscaled delta time to not be affected by slow motion

        transform.Translate(_movement * _speed, Space.World);
    }



}
