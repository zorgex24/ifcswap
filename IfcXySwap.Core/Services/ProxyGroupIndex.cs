using IfcXySwap.Core.Models;

namespace IfcXySwap.Core.Services;

/// <summary>
/// Разбиение прокси на группы соприкасающихся объектов и общий центр каждой группы.
/// </summary>
/// <remarks>
/// Критерий — расстояние между глобальными габаритами: объекты попадают в одну группу,
/// если зазор между их коробками не больше допуска. Связность транзитивная (одиночная
/// привязка): A—B и B—C дают одну группу A—B—C, поэтому цепочка встык любой длины собирается
/// целиком, а форма линии значения не имеет — работает и прямой участок, и поворот трассы.
///
/// Почему габариты, а не расстояние между центрами: у вытянутых объектов (отрезок трубы,
/// балка) центры соседей отстоят на всю длину объекта, и порог по центрам пришлось бы
/// подбирать под каждый файл. Зазор между габаритами у состыкованных объектов равен нулю
/// независимо от их размера.
///
/// На <c>Docs/Sample2.ifc</c> это даёт ровно 4 группы по 3: восемь пар соседей имеют зазор 0,
/// а ближайшая пара из разных групп отстоит на 24 единицы — порог выбирать не из чего.
/// </remarks>
public sealed class ProxyGroupIndex
{
    /// <summary>
    /// Допуск по умолчанию в единицах длины модели: объекты считаются соприкасающимися,
    /// если зазор между габаритами не больше этой величины.
    /// </summary>
    /// <remarks>
    /// Значение намеренно маленькое: объединить лишнее хуже, чем не объединить — разорванную
    /// группу видно в таблице сразу, а лишнее объединение поворачивает объекты вокруг чужого
    /// центра. Файлы с заметными зазорами между элементами обрабатываются увеличенным допуском.
    /// </remarks>
    public const double DefaultTolerance = 0.001;

    private readonly Dictionary<int, ProxyGroupInfo> _byEntityLabel;

    private ProxyGroupIndex(IReadOnlyList<ProxyGroupInfo> groups, Dictionary<int, ProxyGroupInfo> byEntityLabel, double tolerance)
    {
        Groups = groups;
        _byEntityLabel = byEntityLabel;
        Tolerance = tolerance;
    }

    /// <summary>Все найденные группы в порядке возрастания номера.</summary>
    public IReadOnlyList<ProxyGroupInfo> Groups { get; }

    /// <summary>Допуск, с которым построено разбиение.</summary>
    public double Tolerance { get; }

    /// <summary>Групп, в которых больше одного объекта.</summary>
    public int MultiMemberGroups => Groups.Count(g => !g.IsSingle);

    /// <summary>Группа объекта либо <c>null</c>, если у объекта нет габарита.</summary>
    public ProxyGroupInfo? Get(int entityLabel) =>
        _byEntityLabel.TryGetValue(entityLabel, out var group) ? group : null;

    /// <summary>Пустое разбиение — используется, когда габариты не считались.</summary>
    public static ProxyGroupIndex Empty { get; } = new([], [], DefaultTolerance);

    /// <summary>
    /// Построить разбиение по глобальным габаритам из <paramref name="geometry"/>.
    /// </summary>
    /// <param name="geometry">Габариты прокси, посчитанные при открытии файла.</param>
    /// <param name="entityLabels">Объекты, участвующие в разбиении.</param>
    /// <param name="tolerance">Наибольший зазор между габаритами, ещё считающийся касанием.</param>
    public static ProxyGroupIndex Build(
        ProxyGeometryIndex geometry,
        IEnumerable<int> entityLabels,
        double tolerance = DefaultTolerance,
        IProgress<SwapProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(entityLabels);

        if (tolerance < 0)
            throw new ArgumentOutOfRangeException(nameof(tolerance), tolerance, "Допуск не может быть отрицательным.");

        var boxes = entityLabels
            .Select(label => (Label: label, Bounds: geometry.Get(label)?.GlobalBounds))
            .Where(entry => entry.Bounds is not null)
            .Select(entry => (entry.Label, Bounds: entry.Bounds!.Value))
            .OrderBy(entry => entry.Bounds.MinX)
            .ToList();

        var union = new UnionFind(boxes.Count);
        LinkTouching(boxes, tolerance, union, progress, cancellationToken);

        return Assemble(boxes, union, tolerance);
    }

    /// <summary>
    /// Связать соприкасающиеся объекты. Список отсортирован по <c>MinX</c>, поэтому сравнение
    /// идёт заметающей прямой: как только следующий габарит начинается правее, чем кончается
    /// проверяемый, все дальнейшие тем более не касаются — и внутренний цикл прерывается.
    /// Полный перебор пар на файле с тысячами объектов был бы заметно дороже.
    /// </summary>
    private static void LinkTouching(
        List<(int Label, Bounds3D Bounds)> boxes,
        double tolerance,
        UnionFind union,
        IProgress<SwapProgress>? progress,
        CancellationToken cancellationToken)
    {
        for (var i = 0; i < boxes.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var current = boxes[i].Bounds;
            var limit = current.MaxX + tolerance;

            for (var j = i + 1; j < boxes.Count; j++)
            {
                if (boxes[j].Bounds.MinX > limit)
                    break;

                if (Gap(current, boxes[j].Bounds) <= tolerance)
                    union.Union(i, j);
            }

            if (progress is not null && (i % 200 == 0 || i == boxes.Count - 1))
            {
                var percent = boxes.Count > 0 ? (int)(100L * (i + 1) / boxes.Count) : 100;
                progress.Report(new SwapProgress(SwapStage.Measuring, percent,
                    $"Группировка объектов: {i + 1:N0} из {boxes.Count:N0}"));
            }
        }
    }

    /// <summary>Собрать группы из результатов объединения, сохранив порядок появления объектов.</summary>
    private static ProxyGroupIndex Assemble(
        List<(int Label, Bounds3D Bounds)> boxes,
        UnionFind union,
        double tolerance)
    {
        var members = new Dictionary<int, List<int>>();
        foreach (var index in Enumerable.Range(0, boxes.Count))
        {
            var root = union.Find(index);
            if (!members.TryGetValue(root, out var list))
                members[root] = list = [];
            list.Add(index);
        }

        var groups = new List<ProxyGroupInfo>(members.Count);
        var byEntityLabel = new Dictionary<int, ProxyGroupInfo>(boxes.Count);

        // Номера групп идут по наименьшему номеру сущности — так порядок в таблице
        // не зависит от порядка обхода словаря.
        var ordered = members.Values
            .OrderBy(list => list.Min(index => boxes[index].Label))
            .ToList();

        for (var number = 0; number < ordered.Count; number++)
        {
            var indices = ordered[number];
            var group = new ProxyGroupInfo
            {
                Index = number + 1,
                MemberLabels = indices.Select(index => boxes[index].Label).OrderBy(label => label).ToList(),
                Bounds = indices.Select(index => boxes[index].Bounds).Aggregate(Union),
            };

            groups.Add(group);
            foreach (var label in group.MemberLabels)
                byEntityLabel[label] = group;
        }

        return new ProxyGroupIndex(groups, byEntityLabel, tolerance);
    }

    /// <summary>Расстояние между габаритами; 0 — коробки касаются или пересекаются.</summary>
    public static double Gap(Bounds3D first, Bounds3D second)
    {
        var dx = Math.Max(0d, Math.Max(first.MinX - second.MaxX, second.MinX - first.MaxX));
        var dy = Math.Max(0d, Math.Max(first.MinY - second.MaxY, second.MinY - first.MaxY));
        var dz = Math.Max(0d, Math.Max(first.MinZ - second.MaxZ, second.MinZ - first.MaxZ));
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private static Bounds3D Union(Bounds3D first, Bounds3D second) => new(
        Math.Min(first.MinX, second.MinX),
        Math.Min(first.MinY, second.MinY),
        Math.Min(first.MinZ, second.MinZ),
        Math.Max(first.MaxX, second.MaxX),
        Math.Max(first.MaxY, second.MaxY),
        Math.Max(first.MaxZ, second.MaxZ));

    /// <summary>Система непересекающихся множеств: связность цепочки собирается за один проход.</summary>
    private sealed class UnionFind(int count)
    {
        private readonly int[] _parent = Enumerable.Range(0, count).ToArray();

        public int Find(int item)
        {
            while (_parent[item] != item)
                item = _parent[item] = _parent[_parent[item]];
            return item;
        }

        public void Union(int first, int second)
        {
            var a = Find(first);
            var b = Find(second);
            if (a != b)
                _parent[b] = a;
        }
    }
}
