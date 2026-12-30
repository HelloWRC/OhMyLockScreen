using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace OhMyLockScreen.Generators;

[Generator(LanguageNames.CSharp)]
public sealed class ManagedPropertyGenerator : IIncrementalGenerator
{
    private const string AttributeName = "OhMyLockScreen.Core.Properties.ManagedPropertyAttribute";
    private const string BaseName = "OhMyLockScreen.Shared.Models.ManagedObject";
    private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .WithMiscellaneousOptions(SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions |
                                  SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static readonly DiagnosticDescriptor InvalidProperty = new(
        "OMLS001", "托管属性声明无效", "“{0}”需要在继承 ManagedObject 的顶层非泛型 partial 类中声明为 public partial 实例属性，并提供 get 和 set",
        "ManagedProperty", DiagnosticSeverity.Error, true);

    private static readonly DiagnosticDescriptor NameConflict = new(
        "OMLS002", "托管属性成员冲突", "“{0}”与已有成员或继承的托管属性冲突",
        "ManagedProperty", DiagnosticSeverity.Error, true);

    private static readonly DiagnosticDescriptor InvalidOption = new(
        "OMLS003", "托管属性选项无效", "“{0}”的 {1} {2}",
        "ManagedProperty", DiagnosticSeverity.Error, true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var models = context.SyntaxProvider.ForAttributeWithMetadataName(
            AttributeName,
            static (node, _) => node is PropertyDeclarationSyntax,
            static (ctx, _) => GenerateModel(ctx))
            .Where(static result => result.HintName != null);

        context.RegisterSourceOutput(models, static (output, result) =>
        {
            foreach (var diagnostic in result.Diagnostics)
            {
                output.ReportDiagnostic(diagnostic);
            }

            if (result.Source != null)
            {
                output.AddSource(result.HintName!, SourceText.From(result.Source, Encoding.UTF8));
            }
        });
    }

    private static (string? HintName, string? Source, ImmutableArray<Diagnostic> Diagnostics) GenerateModel(
        GeneratorAttributeSyntaxContext context)
    {
        var owner = context.TargetSymbol.ContainingType;
        // 同一模型可分散在多个 partial 声明中，由其首个托管属性输出整个类型。
        var properties = GetProperties(owner);
        if (!SymbolEqualityComparer.Default.Equals(properties.FirstOrDefault().Property, context.TargetSymbol))
        {
            return default;
        }

        var diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();
        var source = Generate(diagnostics, context.SemanticModel.Compilation, owner, properties);
        return (owner.ToDisplayString() + ".ManagedProperties.g.cs", source, diagnostics.ToImmutable());
    }

    private static IEnumerable<(IPropertySymbol Property, AttributeData Attribute)> GetProperties(INamedTypeSymbol type)
    {
        foreach (var property in type.GetMembers().OfType<IPropertySymbol>())
        {
            var attribute = property.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == AttributeName);
            if (attribute != null)
            {
                yield return (property, attribute);
            }
        }
    }

    private static string? Generate(ImmutableArray<Diagnostic>.Builder diagnostics, Compilation compilation, INamedTypeSymbol owner,
        IEnumerable<(IPropertySymbol Property, AttributeData Attribute)> properties)
    {
        var ancestors = new List<INamedTypeSymbol>();
        var parent = owner.BaseType;
        while (parent != null && parent.ToDisplayString() != BaseName)
        {
            ancestors.Add(parent);
            parent = parent.BaseType;
        }

        var validOwner = parent != null && owner.ContainingType == null && !owner.IsGenericType && !owner.IsRecord &&
            owner.DeclaringSyntaxReferences.All(r => r.GetSyntax() is ClassDeclarationSyntax c && c.Modifiers.Any(SyntaxKind.PartialKeyword));
        var inherited = ancestors.FirstOrDefault(t => GetProperties(t).Any());
        var hide = inherited == null ? "" : "new ";
        var viewBase = inherited == null ? "global::OhMyLockScreen.Shared.Models.ManagedBaseValues"
            : inherited.ToDisplayString(TypeFormat) + ".BaseValueView";
        var model = owner.ToDisplayString(TypeFormat);
        var body = new StringBuilder();
        var view = new StringBuilder();

        foreach (var (property, attribute) in properties)
        {
            var name = property.Name;
            var type = property.Type.ToDisplayString(TypeFormat);
            var location = property.Locations.FirstOrDefault();
            if (!validOwner || property.IsStatic || !property.IsPartialDefinition || property.PartialImplementationPart != null ||
                property.GetMethod?.DeclaredAccessibility != Accessibility.Public ||
                property.SetMethod?.DeclaredAccessibility != Accessibility.Public || property.SetMethod.IsInitOnly)
            {
                diagnostics.Add(Diagnostic.Create(InvalidProperty, location, name));
                continue;
            }

            if (owner.GetMembers(name + "Property").Length != 0 || owner.GetMembers("BaseValues").Length != 0 ||
                owner.GetMembers("__managed" + name).Length != 0 ||
                ancestors.Any(t => GetProperties(t).Any(p => p.Property.Name == name)))
            {
                diagnostics.Add(Diagnostic.Create(NameConflict, location, name));
                continue;
            }

            var options = attribute.NamedArguments.ToDictionary(p => p.Key, p => p.Value);
            var factory = options.TryGetValue("DefaultValueFactory", out var f) ? f.Value as string : null;
            var coerce = options.TryGetValue("Coerce", out var c) ? c.Value as string : null;
            var initial = "default!";
            string? error = null;
            if (options.TryGetValue("DefaultValue", out var constant))
            {
                if (constant.Kind == TypedConstantKind.Array && !constant.IsNull)
                {
                    diagnostics.Add(Diagnostic.Create(InvalidOption, location, name, "DefaultValue",
                        "不支持数组常量，请使用 DefaultValueFactory 为每个实例创建数组"));
                    continue;
                }
                if (factory != null || !CanAssign(compilation, constant, property.Type))
                {
                    error = "DefaultValue";
                }
                else
                {
                    initial = constant.IsNull ? "null" : FormatConstant(constant);
                }
            }
            else if (factory != null)
            {
                if (!owner.GetMembers(factory).OfType<IMethodSymbol>().Any(m => m.IsStatic && m.Parameters.Length == 0 &&
                    compilation.ClassifyConversion(m.ReturnType, property.Type).IsImplicit))
                {
                    error = "DefaultValueFactory";
                }
                initial = "@" + factory + "()";
            }

            if (coerce != null && !owner.GetMembers(coerce).OfType<IMethodSymbol>().Any(m =>
                    m.IsStatic && m.Parameters.Length == 1 &&
                    SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, property.Type) &&
                    SymbolEqualityComparer.Default.Equals(m.ReturnType, property.Type)))
            {
                error = "Coerce";
            }
            if (error != null)
            {
                diagnostics.Add(Diagnostic.Create(InvalidOption, location, name, error, "与属性类型不匹配或存在冲突"));
                continue;
            }

            var callback = coerce == null ? "" : ", @" + coerce;
            body.AppendLine($$"""
                private global::OhMyLockScreen.Core.Properties.ManagedValue<{{type}}> __managed{{name}} = new({{initial}});

                public static readonly global::OhMyLockScreen.Core.Properties.ManagedProperty<{{type}}> {{name}}Property =
                    new(typeof({{model}}), nameof(@{{name}}), static owner => ref (({{model}})owner).__managed{{name}}{{callback}});

                public partial {{type}} @{{name}}
                {
                    get => __managed{{name}}.Value;
                    set => SetBaseValue({{name}}Property, value);
                }

            """);
            view.AppendLine($$"""
                    public {{type}} @{{name}}
                    {
                        get => _owner.GetBaseValue({{model}}.{{name}}Property);
                        set => _owner.SetBaseValue({{model}}.{{name}}Property, value);
                    }

            """);
        }

        if (diagnostics.Count > 0)
        {
            return null;
        }

        var header = owner.ContainingNamespace.IsGlobalNamespace ? "" : "namespace " + owner.ContainingNamespace + ";";
        var bindable = owner.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Windows.UI.Xaml.Data.BindableAttribute")
            ? "[global::Windows.UI.Xaml.Data.Bindable]" : "";
        var constructor = inherited == null ? "" : " : base(owner)";
        return $$"""
            // <auto-generated/>
            #nullable enable
            {{header}}

            partial class @{{owner.Name}}
            {
            {{body}}
                [global::System.Text.Json.Serialization.JsonIgnore]
                public {{hide}}BaseValueView BaseValues => (BaseValueView)GetBaseValues();

                protected override global::OhMyLockScreen.Shared.Models.ManagedBaseValues CreateBaseValues() => new BaseValueView(this);

                {{bindable}}
                public {{hide}}partial class BaseValueView : {{viewBase}}
                {
                    private readonly {{model}} _owner;

                    protected internal BaseValueView({{model}} owner){{constructor}}
                    {
                        _owner = owner;
                    }

            {{view}}
                }
            }
            """;
    }

    private static bool CanAssign(Compilation compilation, TypedConstant value, ITypeSymbol target)
    {
        if (value.IsNull)
        {
            return target.IsReferenceType || target.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
        }
        return value.Type != null && compilation.ClassifyConversion(value.Type, target).IsImplicit;
    }

    private static string FormatConstant(TypedConstant value)
    {
        if (value.Kind == TypedConstantKind.Enum && value.Type != null)
        {
            return "(" + value.Type.ToDisplayString(TypeFormat) + ")" + value.Value;
        }
        return value.Value switch
        {
            double.PositiveInfinity => "double.PositiveInfinity",
            double.NegativeInfinity => "double.NegativeInfinity",
            double.NaN => "double.NaN",
            float.PositiveInfinity => "float.PositiveInfinity",
            float.NegativeInfinity => "float.NegativeInfinity",
            float.NaN => "float.NaN",
            float number => number.ToString("R", CultureInfo.InvariantCulture) + "f",
            _ => value.ToCSharpString()
        };
    }
}
