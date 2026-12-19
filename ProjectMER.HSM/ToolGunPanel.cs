using System.Globalization;
using ProjectMER.Features.ClientSideToys;
using ProjectMER.Features.Objects;
using Mirror;
using DisplayKit.Elements;
using DisplayKit.Enums;
using LabApi.Features.Wrappers;
using ProjectMER.Features.ToolGun;
using UnityEngine;
using UnityEngine.UIElements;

namespace ProjectMER.HSM;

// One private canvas per holder. All animation runs on the same clock as the HUD poll.
internal sealed class ToolGunPanel : IDisposable
{
    private const int Width = 380;
    private const float IntroDuration = .62f, SwitchDuration = .32f;
    private static readonly Color Surface = new Color32(10, 19, 28, 235);
    private static readonly Color Ink = new Color32(236, 245, 250, 255);
    private static readonly Color Muted = new Color32(156, 182, 200, 255);
    private static readonly Color Rule = new Color32(64, 87, 104, 220);
    private readonly DisplayCanvas _canvas;
    private readonly ToolGunContentReader _reader = new();
    private readonly DisplayElement _root, _surface, _top, _bottom, _left, _right, _stripe, _rule, _footer;
    private readonly DisplayText _brand, _mode, _target, _badge, _selection, _controls;
    private readonly DisplayText[] _keys = new DisplayText[3], _values = new DisplayText[3];
    private readonly int _height;
    private bool _ready, _disposed, _started;
    private float _openedAt, _changedAt, _sampleAt;
    private ToolGunDisplayContent _data;
    private int[] _glyphs = [];
    private int _visible = -1;
    private bool _animating;
    private NetworkConnection? _viewer;
    private MapEditorObject? _highlight;
    private readonly List<ClientSidePrimitive> _markers = new();
    private Color _accent;
    private string _modeText = "";

    internal ToolGunPanel(DisplayCanvas canvas, int lineHeight)
    {
        _canvas = canvas;
        canvas.Size.Width = Length.Percent(100);
        canvas.Size.Height = Length.Percent(100);
        int pitch = Mathf.Clamp(lineHeight, 20, 28);
        _height = 148 + 3 * pitch;
        _root = canvas.AddElement();
        _root.Position.Position = Position.Absolute;
        _root.Position.Bottom = Length.Percent(6);
        _root.Position.Right = Length.Percent(3);
        _root.Size.Width = Width;
        _root.Size.Height = _height;

        _surface = Rect(0, 0, Width, _height);
        _footer = Rect(1, _height - 37, Width - 2, 36);
        _top = Rect(0, 0, 0, 2);
        _bottom = Rect(Width, _height - 2, 0, 2);
        _left = Rect(0, 0, 1, 0);
        _right = Rect(Width - 1, _height, 1, 0);
        _stripe = Rect(0, 0, 0, 3);
        _rule = Rect(16, 66, Width - 32, 1);
        _brand = Text(16, 8, 195, 21, 13, FontType.RobotoMonoBold);
        _mode = Text(213, 7, 151, 23, 15, right: true);
        _target = Text(16, 29, 260, 32, 22);
        _badge = Text(281, 32, 83, 26, 13, FontType.RobotoMonoBold, true);
        _selection = Text(16, 72, 348, 23, 15);
        for (int i = 0; i < 3; i++)
        {
            int y = 99 + i * pitch;
            _keys[i] = Text(16, y, 83, pitch, 14);
            _values[i] = Text(100, y, 264, pitch, 14, FontType.RobotoMonoBold, true);
        }
        _controls = Text(16, _height - 35, 348, 32, 14);
    }

    internal void Spawn(Player player)
    {
        // A pre-acknowledgement delta can be discarded by DisplayKit. Send a transparent
        // layout, then start the intro on the first update after this canvas is ready.
        _canvas.OnPlayerCanvasConstructed += _ => { if (!_disposed) _ready = true; };
        _viewer = player.ConnectionToClient;
        _canvas.Spawn(player.ReferenceHub);
    }

    internal void Tick(Player player, ToolGunItem gun, float now)
    {
        if (!_ready || _disposed) return;
        if (!_started || now >= _sampleAt)
        {
            _sampleAt = now + .095f;
            SetContent(_reader.Read(player, gun), now);
            ToolGunHandler.TryGetSelectedMapObject(player, out var current);
            if (!current) current = null!;
            if (!ReferenceEquals(current, _highlight)) Mark(current);
        }
        if (_animating) Animate(now);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { Mark(null); }
        finally { _canvas.Destroy(); }
    }

    // Selection geometry is private to this panel and never registered for other observers.
    private void Mark(MapEditorObject? selected)
    {
        _highlight = selected;
        if (_viewer == null || !NetworkServer.active) { _markers.Clear(); return; }
        foreach (var marker in _markers) marker.Destroy(_viewer);
        _markers.Clear();
        if (!selected || !selected!.TryGetComponent<NetworkIdentity>(out var owner) || owner.netId == 0) return;
        if (selected.Base is Features.Serializable.SerializablePrimitive primitive)
        {
            foreach (var edge in SL15.Shared.PrimitiveEdges.Build((int)primitive.PrimitiveType, .025f))
                Add(AdminToys.PrimitiveToyType.Cube, edge.Center, edge.Rotation, edge.Scale);
        }
        if (_markers.Count == 0)
            Add(AdminToys.PrimitiveToyType.Sphere, Vector3.up * .6f, Quaternion.identity, Vector3.one * .12f);

        void Add(AdminToys.PrimitiveToyType type, Vector3 center, Quaternion rotation, Vector3 scale)
        {
            var marker = new ClientSidePrimitive
            {
                NetId = NetworkIdentity.GetNextNetworkId(), ParentNetId = owner.netId,
                IsStatic = true, LocalRotation = rotation, LocalPosition = center,
                Scale = scale, Flags = AdminToys.PrimitiveFlags.Visible,
                Type = type, Color = new Color32(255, 204, 108, 255)
            };
            _markers.Add(marker);
            marker.Spawn(_viewer);
        }
    }

    private void SetContent(ToolGunDisplayContent next, float now)
    {
        bool first = !_started;
        bool change = first || _data.Mode != next.Mode || (next.Mode == ToolGunMode.Create &&
            (_data.Target != next.Target || _data.Badge != next.Badge));
        if (first)
        {
            _openedAt = now;
            _started = true;
            _brand.Content = "PROJECTMER   /   TOOLGUN";
        }
        if (change)
        {
            (_modeText, _accent) = next.Mode switch
            {
                ToolGunMode.Create => ("创建   CREATE", new Color32(101, 236, 190, 255)),
                ToolGunMode.Select => ("选择   SELECT", new Color32(255, 204, 108, 255)),
                ToolGunMode.Delete => ("删除   DELETE", new Color32(255, 119, 110, 255)),
                _ => ("待机   STANDBY", new Color32(124, 202, 255, 255))
            };
            _changedAt = now;
            _animating = true;
            _glyphs = StringInfo.ParseCombiningCharacters(next.Target);
            _visible = -1;
            Label(_mode, _modeText);
        }
        else if (_data.Target != next.Target)
        {
            // A moving crosshair must replace a partial name immediately, never restart the animation.
            _glyphs = [];
            _visible = 0;
            Label(_target, next.Target);
        }

        Label(_badge, next.Badge);
        Label(_selection, next.Selection);
        Label(_controls, next.Controls);
        bool selected = next.Rotation.Length != 0;
        Label(_keys[0], selected ? "世界位置" : "玩家位置");
        Label(_values[0], next.Position);
        Label(_keys[1], selected ? "编辑旋转" : "选择对象");
        Label(_values[1], selected ? next.Rotation : "手电开启时按住瞄准");
        Label(_keys[2], selected ? "编辑缩放" : "切换模式");
        Label(_values[2], selected ? next.Scale : "松开瞄准后切换手电");
        if (first || (_data.Rotation.Length != 0) != selected)
        {
            _values[1].Text.Font = _values[2].Text.Font = selected ? FontType.RobotoMonoBold : FontType.Default;
        }
        _data = next;
    }

    private static void Label(DisplayText text, string value)
    {
        if (text.Content != value) text.Content = value;
    }

    private static void Tint(DisplayElement rect, Color color)
    {
        if (rect.Background.Color.value != color) rect.Background.Color = color;
    }

    private static void Fade(DisplayText text, Color color, float opacity)
    {
        color.a *= opacity;
        if (text.Text.Color.value != color) text.Text.Color = color;
    }

    private static float Ease(float elapsed, float start, float duration)
    {
        float t = Mathf.Clamp01((elapsed - start) / duration);
        return t * t * (3f - 2f * t);
    }

    private void Animate(float now)
    {
        float age = now - _openedAt;
        float change = now - _changedAt;
        float draw = Ease(age, 0, .28f);
        float edge = Ease(age, .10f, .24f);
        float sweep = Ease(change, 0, .28f);
        int width = Mathf.RoundToInt(Width * draw);
        int height = Mathf.RoundToInt(_height * edge);
        if (_top.Size.Width.value.value != width)
        {
            _top.Size.Width = _bottom.Size.Width = width;
            _bottom.Position.Left = Width - width;
        }
        if (_left.Size.Height.value.value != height)
        {
            _left.Size.Height = _right.Size.Height = height;
            _right.Position.Top = _height - height;
        }
        int stripe = Mathf.RoundToInt(width * (.12f + .16f * sweep + .63f * (1f - Mathf.Abs(2f * sweep - 1f))));
        if (_stripe.Size.Width.value.value != stripe) _stripe.Size.Width = stripe;
        Color outline = Color.Lerp(_accent, Rule, sweep);
        Tint(_top, outline);
        Tint(_bottom, outline);
        Tint(_left, outline);
        Tint(_right, outline);
        Tint(_stripe, _accent);
        Tint(_surface, Color.Lerp(Color.clear, Surface, Ease(age, .02f, .25f)));
        Tint(_rule, Color.Lerp(Color.clear, Rule, Ease(age, .17f, .16f)));
        Tint(_footer, new Color(_accent.r, _accent.g, _accent.b, .09f * Ease(age, .35f, .22f)));

        float header = Ease(age, .08f, .14f);
        Fade(_brand, Muted, header);
        Fade(_mode, _accent, header);
        Fade(_badge, _accent, Ease(age, .18f, .16f));
        float title = Mathf.Min(Ease(age, .13f, .34f), Ease(change, 0, .25f));
        int visible = Mathf.CeilToInt(title * _glyphs.Length);
        if (visible != _visible)
        {
            _visible = visible;
            Label(_target, visible == _glyphs.Length ? _data.Target :
                _data.Target.Substring(0, _glyphs[visible]));
        }
        int x = 16 + Mathf.RoundToInt(12f * (1f - title));
        if (_target.Position.Left.value.value != x) _target.Position.Left = x;
        Fade(_target, Color.Lerp(_accent, Ink, title), Ease(age, .13f, .12f));
        Fade(_selection, Ink, Ease(age, .22f, .14f));
        for (int i = 0; i < _keys.Length; i++)
        {
            float row = Ease(age, .27f + i * .055f, .14f);
            Fade(_keys[i], Muted, row);
            Fade(_values[i], Ink, row);
        }
        Fade(_controls, _accent, Ease(age, .42f, .20f) * (.4f + .6f * sweep));
        _animating = age < IntroDuration || change < SwitchDuration;
    }

    private DisplayElement Rect(int x, int y, int width, int height)
    {
        var rect = _root.AddElement();
        Place(rect, x, y, width, height);
        rect.Background.Color = Color.clear;
        return rect;
    }

    private DisplayText Text(int x, int y, int width, int height, int size,
        FontType font = FontType.Default, bool right = false)
    {
        var text = _root.AddText();
        text.Position.Position = Position.Absolute;
        text.Position.Left = x;
        text.Position.Top = y;
        text.Size.Width = width;
        text.Size.Height = height;
        text.Text.Font = font;
        text.Text.FontSize = size;
        text.Text.Align = right ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft;
        text.Text.Wrap = WhiteSpace.NoWrap;
        text.Text.Color = Color.clear;
        return text;
    }

    private static void Place(DisplayElement item, int x, int y, int width, int height)
    {
        item.Position.Position = Position.Absolute;
        item.Position.Left = x;
        item.Position.Top = y;
        item.Size.Width = width;
        item.Size.Height = height;
    }
}
