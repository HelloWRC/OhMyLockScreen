using OhMyLockScreen.Shared.Models.Scene;
using Windows.UI.Core;

namespace OhMyLockScreen.Shared.Abstractions.Services.Scripting;

/// <summary>同一个场景里使用此来源的脚本共享订阅。通知可以来自任意线程，读取在视图线程进行。</summary>
public interface IJsDriverSource<out T>
{
    T GetValue();
    IDisposable Subscribe(Action invalidate);
}

public sealed record JsDriverParameter(string Name, Type Type);

public interface IJsDriverArguments
{
    T Get<T>(int index);
}

/// <summary>变换只在脚本调用时执行，不产生订阅。</summary>
public interface IJsDriverTransform
{
    string Name
    {
        get;
    }
    IReadOnlyList<JsDriverParameter> Parameters
    {
        get;
    }
    Type ReturnType
    {
        get;
    }
    string? Description => null;
    object? Invoke(IJsDriverArguments arguments);
}

public interface IJsDriverObjectWriter
{
    void Write<T>(string name, T value);
}

public interface IJsDriverObjectReader
{
    T Read<T>(string name);
}

/// <summary>成员顺序同时决定 JS 构造函数的参数顺序。</summary>
public interface IJsDriverConverter
{
    Type ValueType
    {
        get;
    }
    string Name
    {
        get;
    }
    IReadOnlyList<JsDriverParameter> Members
    {
        get;
    }
    void Write(IJsDriverObjectWriter writer, object value);
    object Read(IJsDriverObjectReader reader);
}

public abstract class JsDriverConverter<T> : IJsDriverConverter where T : notnull
{
    public Type ValueType => typeof(T);
    public virtual string Name => typeof(T).Name;
    public abstract IReadOnlyList<JsDriverParameter> Members
    {
        get;
    }
    public abstract void Write(IJsDriverObjectWriter writer, T value);
    public abstract T Read(IJsDriverObjectReader reader);

    void IJsDriverConverter.Write(IJsDriverObjectWriter writer, object value) => Write(writer, (T)value);
    object IJsDriverConverter.Read(IJsDriverObjectReader reader) => Read(reader);
}

/// <summary>为公开可读写成员生成嵌套的 JsConverter，支持带无参构造函数的 partial 类或结构体。</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class JsDriverTypeAttribute : Attribute;

internal interface IJsDriverHost
{
    IJsDriverAttachment Attach(SceneSettings scene, CoreDispatcher dispatcher, bool visible = true);
}

internal interface IJsDriverAttachment : IDisposable
{
    void SetVisible(bool visible);
}
