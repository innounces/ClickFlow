using System.Diagnostics;
using ClickFlow.Core.Input;
using ClickFlow.Core.Models;

namespace ClickFlow.Tests;

public enum InputOp
{
    MoveTo,
    ButtonDown,
    ButtonUp,
    Wheel,
    KeyDown,
    KeyUp
}

public sealed record InputAction(
    InputOp Op,
    double TimeMs,
    int X = 0,
    int Y = 0,
    MouseButtonKind Button = MouseButtonKind.Left,
    int Delta = 0,
    bool Horizontal = false,
    int VirtualKey = 0,
    int ScanCode = 0,
    bool Extended = false);

/// <summary>线程安全的虚拟输入设备，记录所有注入动作及高精度时间戳。</summary>
public sealed class FakeInputSimulator : IInputSimulator
{
    private readonly object _sync = new();
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    private readonly List<InputAction> _actions = new();
    private readonly Queue<InputOp> _failOnce = new();
    private readonly HashSet<InputOp> _alwaysFail = new();
    private (int X, int Y) _cursor = (500, 400);

    public (int X, int Y) Cursor
    {
        get { lock (_sync) return _cursor; }
        set { lock (_sync) _cursor = value; }
    }

    public int MoveCount { get; private set; }

    public List<InputAction> Actions
    {
        get { lock (_sync) return _actions.ToList(); }
    }

    public List<InputAction> ActionsOf(InputOp op) => Actions.Where(a => a.Op == op).ToList();

    public void FailOnceOn(InputOp op)
    {
        lock (_sync) _failOnce.Enqueue(op);
    }

    public void AlwaysFailOn(InputOp op)
    {
        lock (_sync) _alwaysFail.Add(op);
    }

    public void ClearActions()
    {
        lock (_sync) _actions.Clear();
    }

    private void Record(InputAction action)
    {
        lock (_sync)
        {
            if (_failOnce.Count > 0 && _failOnce.Peek() == action.Op)
            {
                _failOnce.Dequeue();
                throw new InputSimulationException($"模拟输入失败（{action.Op}）");
            }
            if (_alwaysFail.Contains(action.Op))
                throw new InputSimulationException($"模拟输入失败（{action.Op}）");

            _actions.Add(action);
        }
    }

    private double NowMs => _sw.Elapsed.TotalMilliseconds;

    public (int X, int Y) GetCursorPosition()
    {
        lock (_sync) return _cursor;
    }

    public void MoveTo(int x, int y)
    {
        lock (_sync) _cursor = (x, y);
        MoveCount++;
        Record(new InputAction(InputOp.MoveTo, NowMs, X: x, Y: y));
    }

    public void MouseButton(MouseButtonKind button, bool down)
    {
        Record(new InputAction(down ? InputOp.ButtonDown : InputOp.ButtonUp, NowMs, Button: button));
    }

    public void MouseWheel(int delta, bool horizontal)
    {
        Record(new InputAction(InputOp.Wheel, NowMs, Delta: delta, Horizontal: horizontal));
    }

    public void Key(int virtualKey, int scanCode, bool extended, bool down)
    {
        Record(new InputAction(down ? InputOp.KeyDown : InputOp.KeyUp, NowMs, VirtualKey: virtualKey, ScanCode: scanCode, Extended: extended));
    }
}
