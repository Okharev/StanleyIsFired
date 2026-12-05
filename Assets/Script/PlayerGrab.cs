using OfficeDestruction;
using Player;
using Unity.Mathematics;
using UnityEditor.UI;
using UnityEngine;
using UnityEngine.InputSystem;
public class PlayerGrab : MonoBehaviour
{
    public PlayerInputSource _input;
    public Transform _cameraTransform;
    public Transform _grabbedOffset;
    public LayerMask _InteractMask;
    public float _interactRange = 300f;
    public float _minThrowForce = 500;
    public float _maxThrowForce = 2000;
    public float _chargingSpeed = 1f;
    private bool _isCharging;
    private float _chargeRatio;

    private bool _canGrab = true;
    private GameObject _grabbedObject;

    public void BindInput (PlayerInputSource input) => _input = input;
    // Update is called once per frame
    void Update()
    {
        if (_input.Current.GrabPressed && !_grabbedObject)
        {
            TryGrab();
            return;
        }

        if(_input.Current.ThrowHeld) {ChargeThrow(); Debug.Log("feur");}

        else if (!_input.Current.ThrowHeld && _isCharging)
        {
            float _throwForce = math.lerp(_minThrowForce, _maxThrowForce, _chargeRatio);
            Throw(_grabbedObject, _throwForce);
            _isCharging = false;
            _chargeRatio = 0f;
        }
    }

    public void TryGrab()
    {   
        if (Physics.Raycast(_cameraTransform.position, _cameraTransform.forward, out RaycastHit hit, _interactRange, _InteractMask))
        {
            if(hit.collider.gameObject.layer == LayerMask.NameToLayer("Grabbable"))
            {
                if (_canGrab)
                {
                    Grab(hit.collider.gameObject);
                }
            }
        }
        else Debug.Log("nothing hit");
    }

    public void Grab(GameObject _objectToGrab)
    {
        _objectToGrab.GetComponent<Rigidbody>().isKinematic = true;
        _objectToGrab.transform.position = _grabbedOffset.position;
        _objectToGrab.transform.parent = transform;
        _grabbedObject = _objectToGrab;
        _canGrab = false;
    }

    public void ChargeThrow()
    {
            if (_grabbedObject)
        {
            _isCharging = true;
            _chargeRatio += Time.unscaledDeltaTime * _chargingSpeed;
            _chargeRatio = Mathf.Clamp(_chargeRatio, 0f, 1f);
        }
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
