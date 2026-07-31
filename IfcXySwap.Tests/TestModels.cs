using System.Reflection;
using IfcXySwap.Core;
using IfcXySwap.Core.Services;
using Xbim.Common;
using Xbim.Common.Step21;
using Xbim.Ifc;
using Xbim.Ifc4.Interfaces;
using Xbim.IO;

namespace IfcXySwap.Tests;

/// <summary>
/// Сборка синтетических IFC-моделей для тестов: бинарные образцы не хранятся,
/// каждый тест строит нужную конфигурацию сам.
/// </summary>
/// <remarks>
/// Сущности создаются по простому имени типа, а тип разрешается в сборке нужной схемы.
/// Это позволяет одному и тому же коду собирать модель и в Ifc2x3, и в Ifc4 —
/// что и требуется тесту на совпадение результата между схемами.
/// </remarks>
internal static class TestModels
{
    private static readonly Dictionary<(XbimSchemaVersion, string), Type> TypeCache = new();
    private static readonly object CacheLock = new();

    /// <summary>Схемы, покрытые тестами.</summary>
    public static TheoryData<XbimSchemaVersion> SupportedSchemas => new()
    {
        XbimSchemaVersion.Ifc2X3,
        XbimSchemaVersion.Ifc4,
    };

    /// <summary>Создать пустую модель в памяти.</summary>
    public static IfcStore CreateModel(XbimSchemaVersion schema)
    {
        IfcModelProviders.EnsureConfigured();
        return IfcStore.Create(IfcEditorCredentials.Create(), schema, XbimStoreType.InMemoryModel);
    }

    /// <summary>Создать сущность схемы по простому имени типа (например, <c>IfcCartesianPoint</c>).</summary>
    public static dynamic New(IfcStore model, string typeName) =>
        model.Instances.New(ResolveType(model.SchemaVersion, typeName));

    /// <summary>Точка: двумерная, если <paramref name="z"/> не задан.</summary>
    public static dynamic NewPoint(IfcStore model, double x, double y, double? z = null)
    {
        var point = New(model, "IfcCartesianPoint");
        if (z.HasValue)
            point.SetXYZ(x, y, z.Value);
        else
            point.SetXY(x, y);
        return point;
    }

    /// <summary>Направление — используется для проверки, что оси не меняются.</summary>
    public static dynamic NewDirection(IfcStore model, double x, double y, double? z = null)
    {
        var direction = New(model, "IfcDirection");
        if (z.HasValue)
            direction.SetXYZ(x, y, z.Value);
        else
            direction.SetXY(x, y);
        return direction;
    }

    /// <summary><c>IfcAxis2Placement3D</c> с необязательными осями.</summary>
    public static dynamic NewAxis3D(IfcStore model, dynamic location, dynamic? axis = null, dynamic? refDirection = null)
    {
        var placement = New(model, "IfcAxis2Placement3D");
        placement.Location = location;
        if (axis is not null)
            placement.Axis = axis;
        if (refDirection is not null)
            placement.RefDirection = refDirection;
        return placement;
    }

    /// <summary><c>IfcAxis2Placement2D</c>.</summary>
    public static dynamic NewAxis2D(IfcStore model, dynamic location, dynamic? refDirection = null)
    {
        var placement = New(model, "IfcAxis2Placement2D");
        placement.Location = location;
        if (refDirection is not null)
            placement.RefDirection = refDirection;
        return placement;
    }

    /// <summary><c>IfcLocalPlacement</c>, при необходимости вложенный в родительское размещение.</summary>
    public static dynamic NewLocalPlacement(IfcStore model, dynamic relativePlacement, dynamic? placementRelTo = null)
    {
        var placement = New(model, "IfcLocalPlacement");
        placement.RelativePlacement = relativePlacement;
        if (placementRelTo is not null)
            placement.PlacementRelTo = placementRelTo;
        return placement;
    }

    /// <summary>Размещение в точке (x, y, z) без поворота.</summary>
    public static dynamic NewLocalPlacementAt(IfcStore model, double x, double y, double z, dynamic? placementRelTo = null) =>
        NewLocalPlacement(model, NewAxis3D(model, NewPoint(model, x, y, z)), placementRelTo);

    /// <summary><c>IfcBuildingElementProxy</c> с заданным размещением.</summary>
    public static dynamic NewProxy(IfcStore model, string name, dynamic? objectPlacement = null) =>
        NewProduct(model, "IfcBuildingElementProxy", name, objectPlacement);

    /// <summary>Продукт произвольного типа — для проверки, что чужие объекты не сдвигаются.</summary>
    public static dynamic NewProduct(IfcStore model, string typeName, string name, dynamic? objectPlacement = null)
    {
        var product = New(model, typeName);
        product.GlobalId = Guid.NewGuid().ToString("N")[..22];
        product.Name = name;
        if (objectPlacement is not null)
            product.ObjectPlacement = objectPlacement;
        return product;
    }

    /// <summary>Полилиния — ссылка на точки из геометрии, а не из размещения.</summary>
    public static dynamic NewPolyline(IfcStore model, params dynamic[] points)
    {
        var polyline = New(model, "IfcPolyline");
        foreach (var point in points)
            polyline.Points.Add(point);
        return polyline;
    }

    /// <summary>Открыть сессию по модели, сохранённой во временный файл.</summary>
    public static TempFile SaveToTempFile(IfcStore model, string suffix = ".ifc")
    {
        var file = new TempFile(suffix);
        model.SaveAs(file.Path, StorageType.Ifc);
        return file;
    }

    /// <summary>Координаты точки вставки продукта — для проверок «до и после».</summary>
    public static (double X, double Y, double? Z) GetPlacementCoordinates(IIfcProduct product)
    {
        var local = (IIfcLocalPlacement)product.ObjectPlacement!;
        var location = local.RelativePlacement switch
        {
            IIfcAxis2Placement3D placement3D => placement3D.Location,
            IIfcAxis2Placement2D placement2D => placement2D.Location,
            _ => throw new InvalidOperationException("Неожиданный тип RelativePlacement"),
        };

        var count = location.Coordinates.Count;
        return ((double)location.X, (double)location.Y, count >= 3 ? (double)location.Z : null);
    }

    /// <summary>Найти продукт по имени.</summary>
    public static IIfcProduct GetProductByName(IModel model, string name) =>
        model.Instances.OfType<IIfcProduct>().First(p => string.Equals(p.Name?.ToString(), name, StringComparison.Ordinal));

    private static Type ResolveType(XbimSchemaVersion schema, string typeName)
    {
        lock (CacheLock)
        {
            if (TypeCache.TryGetValue((schema, typeName), out var cached))
                return cached;

            var assembly = SchemaAssembly(schema);
            var type = assembly.GetExportedTypes().FirstOrDefault(t =>
                           t.Name == typeName && !t.IsNested && !t.IsAbstract && !t.IsInterface)
                       ?? throw new InvalidOperationException($"Тип {typeName} не найден в схеме {schema}");

            return TypeCache[(schema, typeName)] = type;
        }
    }

    private static Assembly SchemaAssembly(XbimSchemaVersion schema) => schema switch
    {
        XbimSchemaVersion.Ifc2X3 => typeof(Xbim.Ifc2x3.GeometryResource.IfcCartesianPoint).Assembly,
        XbimSchemaVersion.Ifc4 => typeof(Xbim.Ifc4.GeometryResource.IfcCartesianPoint).Assembly,
        XbimSchemaVersion.Ifc4x3 => typeof(Xbim.Ifc4x3.GeometryResource.IfcCartesianPoint).Assembly,
        _ => throw new NotSupportedException($"Схема {schema} не поддерживается тестовой фабрикой"),
    };
}

/// <summary>Временный файл, удаляемый вместе со всем каталогом по завершении теста.</summary>
internal sealed class TempFile : IDisposable
{
    private readonly string _directory;

    public TempFile(string suffix = ".ifc")
    {
        _directory = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "IfcXySwapTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        Path = System.IO.Path.Combine(_directory, "model" + suffix);
    }

    /// <summary>Полный путь к файлу.</summary>
    public string Path { get; }

    /// <summary>Путь к файлу-соседу в том же каталоге.</summary>
    public string Sibling(string fileName) => System.IO.Path.Combine(_directory, fileName);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Временный каталог подчистит ОС — падать из-за него в тестах смысла нет.
        }
    }
}
