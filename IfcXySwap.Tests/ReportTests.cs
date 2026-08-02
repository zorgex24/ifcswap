using System.Globalization;
using System.Text;
using IfcXySwap.Core.Models;
using IfcXySwap.Core.Services;
using Xbim.Common.Step21;

namespace IfcXySwap.Tests;

/// <summary>Формирование CSV-отчёта и подсказка пути сохранения.</summary>
public sealed class ReportTests
{
    /// <summary>Разделитель «;», точка как десятичный разделитель, экранирование по RFC 4180.</summary>
    [Fact]
    public void Csv_UsesSemicolonSeparator_AndInvariantNumbers()
    {
        var report = BuildReport();
        var csv = new ReportWriter().Build(report);
        var lines = csv.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(2, lines.Length);
        Assert.StartsWith("#;EntityLabel;GlobalId;Name;Тип;", lines[0]);

        var cells = lines[1].Split(';');
        Assert.Equal("1", cells[0]);
        Assert.Equal("42", cells[1]);
        Assert.Equal("1.5", cells[5]);       // X — точка, а не запятая
        Assert.Equal("-2.25", cells[6]);     // Y
        Assert.Equal("3.75", cells[7]);      // Z

        // Значение с точкой с запятой должно быть заключено в кавычки.
        Assert.Contains("\"Клонирована точка; создано размещение\"", lines[1]);
    }

    /// <summary>Столбцы отчёта включают <c>EntityLabel</c> и <c>Note</c> сверх экранных.</summary>
    [Fact]
    public void Csv_ContainsEntityLabelAndNoteColumns()
    {
        var header = new ReportWriter().Build(BuildReport())
            .Split(Environment.NewLine)[0]
            .Split(';');

        Assert.Contains("EntityLabel", header);
        Assert.Contains("Note", header);
        Assert.Contains("Статус", header);
    }

    /// <summary>Файл пишется в UTF-8 с BOM — иначе Excel ломает кириллицу.</summary>
    [Fact]
    public void CsvFile_IsWrittenAsUtf8WithBom()
    {
        using var temp = new TempFile(".csv");
        new ReportWriter().Write(BuildReport(), temp.Path);

        var bytes = File.ReadAllBytes(temp.Path);
        Assert.True(bytes.Length > 3);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);

        var text = Encoding.UTF8.GetString(bytes[3..]);
        Assert.Contains("Тип", text);
    }

    /// <summary>Пустой отчёт содержит только заголовок.</summary>
    [Fact]
    public void EmptyReport_ProducesHeaderOnly()
    {
        var csv = new ReportWriter().Build(new SwapReport());
        var lines = csv.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        Assert.Single(lines);
    }

    /// <summary>Путь по умолчанию — <c>&lt;имя&gt;_xy.ifc</c> рядом с исходником.</summary>
    [Theory]
    [InlineData(@"C:\models\house.ifc", "house_xy.ifc")]
    [InlineData(@"C:\models\house.IFC", "house_xy.ifc")]
    [InlineData(@"C:\models\house.ifczip", "house_xy.ifczip")]
    public void SuggestOutputPath_AppendsSuffixNextToSource(string source, string expectedFileName)
    {
        var suggested = IfcSwapSession.SuggestOutputPath(source);

        Assert.Equal(expectedFileName, Path.GetFileName(suggested));
        Assert.Equal(Path.GetDirectoryName(Path.GetFullPath(source)), Path.GetDirectoryName(suggested));
    }

    /// <summary>Совпадение путей распознаётся с учётом регистра и относительных сегментов.</summary>
    [Fact]
    public void IsSamePath_RecognisesEquivalentPaths()
    {
        Assert.True(IfcXySwapper.IsSamePath(@"C:\models\house.ifc", @"c:\models\.\house.ifc"));
        Assert.True(IfcXySwapper.IsSamePath(@"C:\models\sub\..\house.ifc", @"C:\models\house.ifc"));
        Assert.False(IfcXySwapper.IsSamePath(@"C:\models\house.ifc", @"C:\models\house_xy.ifc"));
        Assert.False(IfcXySwapper.IsSamePath(null, @"C:\models\house.ifc"));
    }

    /// <summary>Сохранение поверх исходного файла запрещено.</summary>
    [Fact]
    public void SavingOverSourceFile_IsRejected()
    {
        using var source = BuildSingleProxyFile();
        using var session = IfcSwapSession.Open(source.Path);

        var exception = Assert.Throws<ArgumentException>(() => session.ApplyAndSave(source.Path));
        Assert.Contains("совпадает с исходным", exception.Message);
    }

    /// <summary>Повторное применение правки к той же сессии запрещено.</summary>
    [Fact]
    public void ApplyingTwice_IsRejected()
    {
        using var source = BuildSingleProxyFile();
        using var session = IfcSwapSession.Open(source.Path);

        session.ApplyAndSave(source.Sibling("first.ifc"));

        var exception = Assert.Throws<InvalidOperationException>(() => session.ApplyAndSave(source.Sibling("second.ifc")));
        Assert.Contains("уже применена", exception.Message);
    }

    /// <summary>Сводка считает обработанные, изменяемые и пропущенные объекты раздельно.</summary>
    [Fact]
    public void Summary_CountsProcessableChangedAndSkipped()
    {
        var report = new SwapReport
        {
            ProxiesFound = 4,
            Items =
            [
                new ProxyPlacementInfo { Index = 1, Status = SwapStatus.Ready },
                new ProxyPlacementInfo { Index = 2, Status = SwapStatus.NoGeometry },
                new ProxyPlacementInfo { Index = 3, Status = SwapStatus.NoPlacement },
                new ProxyPlacementInfo { Index = 4, Status = SwapStatus.GridPlacementNotSupported },
            ],
        };

        Assert.Equal(1, report.Processable);
        Assert.Equal(1, report.WillChange);
        Assert.Equal(3, report.Skipped);
        Assert.True(report.CanSave);
        Assert.Null(report.BlockingReason);
        Assert.Equal(3, report.SkipReasons.Count);
        Assert.Equal(1, report.SkipReasons[SwapStatus.NoPlacement]);
    }

    /// <summary>Отчёт с прогресса не зависит от текущей культуры потока.</summary>
    [Fact]
    public void Csv_IsCultureIndependent()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            // В ru-RU десятичный разделитель — запятая; в файле всё равно должна быть точка.
            CultureInfo.CurrentCulture = new CultureInfo("ru-RU");
            var csv = new ReportWriter().Build(BuildReport());

            Assert.Contains("1.5", csv);
            Assert.DoesNotContain("1,5", csv);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    private static SwapReport BuildReport() => new()
    {
        SourcePath = @"C:\models\house.ifc",
        Schema = XbimSchemaVersion.Ifc4,
        TotalEntities = 100,
        ProxiesFound = 1,
        Items =
        [
            new ProxyPlacementInfo
            {
                Index = 1,
                EntityLabel = 42,
                GlobalId = "0abc",
                Name = "Прокси",
                IfcType = "IfcBuildingElementProxy",
                X = 1.5,
                Y = -2.25,
                Z = 3.75,
                NewX = -2.25,
                NewY = 1.5,
                GlobalBefore = new GlobalCoordinates(1.5, -2.25, 3.75),
                GlobalAfter = new GlobalCoordinates(-2.25, 1.5, 3.75),
                Status = SwapStatus.Swapped,
                Note = "Клонирована точка; создано размещение",
            },
        ],
    };

    private static TempFile BuildSingleProxyFile()
    {
        using var model = TestModels.CreateModel(XbimSchemaVersion.Ifc4);
        using (var transaction = model.BeginTransaction("build"))
        {
            TestModels.NewBoxProxy(model, "Proxy", TestModels.NewLocalPlacementAt(model, 1, 2, 3));
            transaction.Commit();
        }

        return TestModels.SaveToTempFile(model);
    }
}
