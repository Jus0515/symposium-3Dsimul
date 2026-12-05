using UnityEngine;
using UnityEngine.InputSystem;

/// Orbit camera: right-drag = orbit, wheel = zoom, WASD = pan (overview).
public class SimCamera : MonoBehaviour
{
    public Transform follow;
    public bool inputEnabled = true;
    Vector3 pivot = new Vector3(10f, 0f, 10f);
    float yaw = -20f, pitch = 35f, distance = 35f;

    public void SetOverview(Vector3 center, float size)
    {
        follow = null;
        pivot = center;
        distance = Mathf.Clamp(size * 0.85f, 8f, 250f);
        yaw = -20f;
        pitch = 38f;
    }

    public void Follow(Transform t)
    {
        follow = t;
        distance = 5.5f;
        pitch = 22f;
        yaw = -25f;
    }

    void LateUpdate()
    {
        float dt = Time.unscaledDeltaTime;
        var mouse = inputEnabled ? Mouse.current : null;
        var kb = inputEnabled && GUIUtility.keyboardControl == 0 ? Keyboard.current : null;
        if (mouse != null)
        {
            if (mouse.rightButton.isPressed)
            {
                Vector2 d = mouse.delta.ReadValue();
                yaw += d.x * 0.2f;
                pitch = Mathf.Clamp(pitch - d.y * 0.2f, 3f, 88f);
            }
            float s = mouse.scroll.ReadValue().y;
            if (Mathf.Abs(s) > 0.01f) distance = Mathf.Clamp(distance * (s > 0 ? 0.9f : 1.1f), 2f, 300f);
        }
        if (kb != null)
        {
            Vector3 move = Vector3.zero;
            if (kb.wKey.isPressed) move += Vector3.forward;
            if (kb.sKey.isPressed) move += Vector3.back;
            if (kb.aKey.isPressed) move += Vector3.left;
            if (kb.dKey.isPressed) move += Vector3.right;
            if (move != Vector3.zero)
            {
                follow = null;
                pivot += Quaternion.Euler(0f, yaw, 0f) * move * distance * 0.6f * dt;
            }
        }
        if (follow != null) pivot = Vector3.Lerp(pivot, follow.position, 1f - Mathf.Exp(-6f * dt));

        Quaternion rot = Quaternion.Euler(pitch, yaw, 0f);
        transform.SetPositionAndRotation(pivot - rot * Vector3.forward * distance, rot);
    }
}
