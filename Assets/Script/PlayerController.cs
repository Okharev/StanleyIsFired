using OfficeDestruction;
using Unity.Mathematics;
using UnityEditor.UI;
using UnityEngine;
using UnityEngine.InputSystem;
public class PlayerController : MonoBehaviour
{
    private Vector2 _inputMove;
    public float _speedMoveFactor;
    public Transform _cameraTransform;
    public Transform _grabbedOffset;
    public LayerMask _InteractMask;
    public float _interactRange = 300f;
    public float _minThrowForce = 500;
    public float _maxThrowForce = 2000;
    public float _chargingSpeed;
    private bool _isCharging;
    private float _chargeRatio;

    private bool _canGrab = true;
    private GameObject _grabbedObject;

    // Update is called once per frame
    void Update()
    {
        Movement();
        if (_isCharging)
        {
            _chargeRatio += Time.unscaledDeltaTime * _chargingSpeed;
            _chargeRatio = Mathf.Clamp(_chargeRatio, 0f, 1f);
        }
    }

    public void OnPlayerMove(InputAction.CallbackContext context)
    {
        _inputMove = context.ReadValue<Vector2>();
    }

    public void OnPlayerInteract(InputAction.CallbackContext context)
    {    
        if (context.started && _grabbedObject)
        {
            _isCharging = true;
            _chargeRatio = 0;
        }

        else if (Physics.Raycast(_cameraTransform.position, _cameraTransform.forward, out RaycastHit hit, _interactRange, _InteractMask))
        {
            if(hit.collider.gameObject.layer == LayerMask.NameToLayer("Grabbable"))
            {
                if (_canGrab)
                {
                    Grab(hit.collider.gameObject);
                }
            }
        }

        if (context.canceled && _isCharging)
        {
            float _throwForce = math.lerp(_minThrowForce, _maxThrowForce, _chargeRatio);
            Throw(_grabbedObject, _throwForce);
            _isCharging = false;
            _chargeRatio = 0f;
        }
    }

    private void Movement()
    {
        Vector3 _movement = new Vector3(_inputMove.x, 0.0f, _inputMove.y);
        float _speed = _speedMoveFactor * Time.unscaledDeltaTime; // Use of unscaled delta time to not be affected by slow motion
        transform.Translate(_movement * _speed, Space.Self);
    }

    public void Grab(GameObject _objectToGrab)
    {
        _objectToGrab.GetComponent<Rigidbody>().isKinematic = true;
        _objectToGrab.transform.position = _grabbedOffset.position;
        _objectToGrab.transform.parent = transform;
        _grabbedObject = _objectToGrab;
        _canGrab = false;
    }
    
    public void Throw(GameObject _objectToThrow, float _throwForce)
    {
        _objectToThrow.transform.parent = null;
        Rigidbody rb =_objectToThrow.GetComponent<Rigidbody>();
        rb.isKinematic = false;
        rb.AddForce(_cameraTransform.forward*_throwForce);
        Debug.Log(transform.forward*_throwForce);
        _canGrab = true;
        _grabbedObject = null;
    }

}
