namespace SshTunnels.Models;

/// <summary>下拉框选项。</summary>
public sealed class Choice<T>
{
    public Choice(T value, string label)
    {
        Value = value;
        Label = label;
    }

    public T Value { get; }
    public string Label { get; }

    public override string ToString() => Label;
}
