using System.Collections.Generic;
using UnityEngine;

/// On-screen touch controls for phones and tablets: a floating virtual joystick (left side),
/// drag-to-look (right side) and round buttons. Appears automatically on mobile browsers or on the
/// first touch; desktop keyboard/mouse play is unaffected.
/// Call Update() at the start of the game's Update and Draw() from OnGUI.
public class TouchUI
{
    class Btn { public string id, label; public Vector2 c; public float r; public bool held, down, up; public int finger = -1; }

    public static bool Enabled { get; private set; }

    readonly List<Btn> btns = new List<Btn>();
    public bool joystick, look;
    int joyF = -1, lookF = -1;
    Vector2 joyO, joyP, lookLast;

    /// Joystick deflection, x right / y forward, magnitude 0..1.
    public Vector2 Move { get; private set; }
    /// Look drag this frame in degrees (x = yaw right, y = pitch up).
    public Vector2 Look { get; private set; }
    /// A touch began this frame that did not land on a button.
    public bool AnyTap { get; private set; }

    static float S => Mathf.Min(Screen.width, Screen.height);

    /// Adds a button centred at (fx, fy) as screen fractions from the top-left, radius r as a fraction of the short side.
    public TouchUI Button(string id, string label, float fx, float fy, float r = .09f)
    {
        btns.Add(new Btn { id = id, label = label, c = new Vector2(fx, fy), r = r });
        return this;
    }

    static Vector2 Center(Btn b) => new Vector2(b.c.x * Screen.width, b.c.y * Screen.height);

    public static void Detect()
    {
        if (Enabled || !(Application.isMobilePlatform || Input.touchCount > 0)) return;
        Enabled = true;
        Input.simulateMouseWithTouches = false;   // touches drive the controls, not fake mouse clicks
    }

    public void Update()
    {
        Detect();
        foreach (var b in btns) { b.down = b.up = false; }
        Look = Vector2.zero; AnyTap = false;
        if (!Enabled) { Move = Vector2.zero; return; }

        for (int i = 0; i < Input.touchCount; i++)
        {
            var t = Input.GetTouch(i);
            var p = new Vector2(t.position.x, Screen.height - t.position.y);   // GUI coordinates (y down)
            switch (t.phase)
            {
                case TouchPhase.Began:
                    Btn hit = btns.Find(b => b.finger < 0 && (p - Center(b)).magnitude < b.r * S * 1.2f);
                    if (hit != null) { hit.finger = t.fingerId; hit.held = hit.down = true; break; }
                    AnyTap = true;
                    if (joystick && joyF < 0 && p.x < Screen.width * .45f) { joyF = t.fingerId; joyO = joyP = p; }
                    else if (look && lookF < 0) { lookF = t.fingerId; lookLast = p; }
                    break;
                case TouchPhase.Moved:
                case TouchPhase.Stationary:
                    if (t.fingerId == joyF) joyP = p;
                    if (t.fingerId == lookF)
                    {
                        var d = p - lookLast; lookLast = p;
                        Look += new Vector2(d.x, -d.y) / S * 160f;
                    }
                    break;
                case TouchPhase.Ended:
                case TouchPhase.Canceled:
                    foreach (var b in btns) if (b.finger == t.fingerId) { b.finger = -1; b.held = false; b.up = true; }
                    if (t.fingerId == joyF) joyF = -1;
                    if (t.fingerId == lookF) lookF = -1;
                    break;
            }
        }
        if (joyF >= 0)
        {
            var d = (joyP - joyO) / (S * .12f);
            Move = Vector2.ClampMagnitude(new Vector2(d.x, -d.y), 1);
        }
        else Move = Vector2.zero;
    }

    Btn Find(string id) => btns.Find(b => b.id == id);
    public bool Held(string id) => Find(id)?.held ?? false;
    public bool Down(string id) => Find(id)?.down ?? false;
    public bool Up(string id) => Find(id)?.up ?? false;

    public void Draw()
    {
        if (!Enabled) return;
        var tex = G.Circle().texture;
        var old = GUI.color;
        if (joystick)
        {
            Vector2 o = joyF >= 0 ? joyO : new Vector2(Screen.width * .16f, Screen.height * .74f);
            float R = S * .12f;
            GUI.color = new Color(0, 0, 0, .3f);
            GUI.DrawTexture(new Rect(o.x - R * 1.06f, o.y - R * 1.06f, R * 2.12f, R * 2.12f), tex);
            GUI.color = new Color(1, 1, 1, joyF >= 0 ? .25f : .14f);
            GUI.DrawTexture(new Rect(o.x - R, o.y - R, R * 2, R * 2), tex);
            var k = o + new Vector2(Move.x, -Move.y) * R;
            GUI.color = new Color(1, 1, 1, joyF >= 0 ? .6f : .3f);
            GUI.DrawTexture(new Rect(k.x - R * .45f, k.y - R * .45f, R * .9f, R * .9f), tex);
        }
        foreach (var b in btns)
        {
            var c = Center(b); float r = b.r * S;
            GUI.color = new Color(0, 0, 0, b.held ? .45f : .35f);                     // dark backing: readable on snow or sky
            GUI.DrawTexture(new Rect(c.x - r * 1.06f, c.y - r * 1.06f, r * 2.12f, r * 2.12f), tex);
            GUI.color = new Color(1, 1, 1, b.held ? .45f : .18f);
            GUI.DrawTexture(new Rect(c.x - r, c.y - r, r * 2, r * 2), tex);
            GUI.color = old;
            G.Text(new Rect(c.x - r, c.y - r, r * 2, r * 2), b.label, Mathf.Clamp(b.r * .28f, .018f, .03f) * S / Screen.height, TextAnchor.MiddleCenter);
        }
        GUI.color = old;
    }
}
