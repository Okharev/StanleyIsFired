using UnityEngine;
using UnityEngine.InputSystem;
public class PlayerMove : MonoBehaviour
{
    private Vector2 _inputMove;
    public float _speedMoveFactor;
    public Transform _cameraTransform;
    public LayerMask _InteractMask;

    // Update is called once per frame
    void Update()
    {
        Movement();
    }

    public void OnPlayerMove(InputAction.CallbackContext context)
    {
        _inputMove = context.ReadValue<Vector2>();
    }

    public void OnPlayerInteract(InputAction.CallbackContext context)
    {
        //Debug.DrawRay(_cameraTransform.position, _cameraTransform.forward * 100f, Color.red);
        if (Physics.Raycast(_cameraTransform.position, _cameraTransform.forward, out RaycastHit hit, 100f, _InteractMask))
        {
            print("hit.collider.gameObject.layer");
            if(hit.collider.gameObject.layer == LayerMask.NameToLayer("Grabbable"))
            {
                Grab();
            }
        }
    }

    private void Movement()
    {
        Vector3 _movement = new Vector3(_inputMove.x, 0.0f, _inputMove.y);
        float _speed = _speedMoveFactor * Time.unscaledDeltaTime; // Use of unscaled delta time to not be affected by slow motion
        transform.Translate(_movement * _speed, Space.World);
    }

    public void Grab()
    {
        print("feur");
    }
    


}
