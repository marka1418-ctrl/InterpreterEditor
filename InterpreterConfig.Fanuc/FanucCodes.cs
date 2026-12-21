namespace InterpreterConfig.Fanuc;

/// <summary>An argument a Fanuc code is written with.</summary>
/// <param name="Address">The address.</param>
/// <param name="Description">What it means.</param>
/// <param name="Unit">What the value means.</param>
public sealed record FanucArgument(string Address, string Description, ArgumentUnit Unit = ArgumentUnit.Number);

/// <summary>A G or M code of the Fanuc milling controls.</summary>
/// <param name="Code">Normalized name.</param>
/// <param name="Group">Modal group of a G code, <see cref="FanucCodes.NoGroup"/> for an M code.</param>
/// <param name="Description">What the code does.</param>
public sealed record FanucCode(string Code, int Group, string Description);

/// <summary>
/// The G and M codes of the Fanuc milling controls (Series 0i/30i) with their modal groups, after the programming
/// manual. The command list shows a code the base interpreter does not read, so that it can be given an execution.
/// </summary>
public static class FanucCodes
{
  /// <summary>Group of an M code, an address or an unknown code.</summary>
  public const int NoGroup = -1;

  private static readonly Dictionary<int, string> GroupNames = new()
  {
    [0] = "00 — немодальные",
    [1] = "01 — интерполяция",
    [2] = "02 — выбор плоскости",
    [3] = "03 — абсолютные / в приращениях",
    [5] = "05 — режим подачи",
    [6] = "06 — единицы измерения",
    [7] = "07 — коррекция на радиус",
    [8] = "08 — коррекция на длину",
    [9] = "09 — постоянные циклы",
    [10] = "10 — возврат в цикле",
    [11] = "11 — масштабирование",
    [12] = "12 — модальный вызов макроса",
    [13] = "13 — постоянная скорость резания",
    [14] = "14 — системы координат",
    [15] = "15 — режим резания",
    [16] = "16 — поворот системы координат",
    [17] = "17 — полярные координаты",
    [21] = "21 — полярная интерполяция",
  };

  private static readonly FanucCode[] Table =
  [
    new("G0", 1, "Ускоренное перемещение"),
    new("G1", 1, "Линейная интерполяция"),
    new("G2", 1, "Круговая интерполяция по часовой стрелке"),
    new("G3", 1, "Круговая интерполяция против часовой стрелки"),
    new("G4", 0, "Пауза"),
    new("G9", 0, "Точный останов в кадре"),
    new("G10", 0, "Ввод данных из программы (смещения, коррекции)"),
    new("G11", 0, "Отмена ввода данных из программы"),
    new("G12", 21, "Полярная интерполяция (вариант записи G12.1)"),
    new("G12.1", 21, "Полярная интерполяция"),
    new("G13", 21, "Отмена полярной интерполяции (вариант записи G13.1)"),
    new("G13.1", 21, "Отмена полярной интерполяции"),
    new("G15", 17, "Отмена полярных координат"),
    new("G16", 17, "Полярные координаты"),
    new("G17", 2, "Плоскость XY"),
    new("G18", 2, "Плоскость ZX"),
    new("G19", 2, "Плоскость YZ"),
    new("G20", 6, "Ввод в дюймах"),
    new("G21", 6, "Ввод в миллиметрах"),
    new("G27", 0, "Проверка возврата в референтную точку"),
    new("G28", 0, "Возврат в референтную точку"),
    new("G29", 0, "Перемещение из референтной точки"),
    new("G30", 0, "Возврат во вторую, третью, четвёртую референтную точку"),
    new("G30.1", 0, "Возврат в плавающую референтную точку"),
    new("G31", 0, "Пропуск (измерение щупом)"),
    new("G33", 1, "Нарезание резьбы"),
    new("G37", 0, "Автоматическое измерение длины инструмента"),
    new("G38", 0, "Сохранение вектора коррекции на радиус"),
    new("G39", 0, "Круговой переход на углу при коррекции на радиус"),
    new("G40", 7, "Отмена коррекции на радиус"),
    new("G41", 7, "Коррекция на радиус слева"),
    new("G42", 7, "Коррекция на радиус справа"),
    new("G43", 8, "Коррекция на длину, плюс"),
    new("G43.1", 8, "Коррекция на длину по оси инструмента"),
    new("G43.4", 8, "Управление центром инструмента (тип 1)"),
    new("G43.5", 8, "Управление центром инструмента (тип 2)"),
    new("G44", 8, "Коррекция на длину, минус"),
    new("G49", 8, "Отмена коррекции на длину"),
    new("G50", 11, "Отмена масштабирования"),
    new("G51", 11, "Масштабирование"),
    new("G52", 0, "Локальная система координат"),
    new("G53", 0, "Перемещение в системе координат станка"),
    new("G53.1", 0, "Ориентация инструмента по наклонной плоскости"),
    new("G54", 14, "Система координат детали 1"),
    new("G54.1", 14, "Дополнительные системы координат детали"),
    new("G55", 14, "Система координат детали 2"),
    new("G56", 14, "Система координат детали 3"),
    new("G57", 14, "Система координат детали 4"),
    new("G58", 14, "Система координат детали 5"),
    new("G59", 14, "Система координат детали 6"),
    new("G61", 15, "Режим точного останова"),
    new("G62", 15, "Автоматическая коррекция подачи на углах"),
    new("G63", 15, "Режим нарезания резьбы метчиком"),
    new("G64", 15, "Режим резания"),
    new("G65", 0, "Вызов макропрограммы"),
    new("G66", 12, "Модальный вызов макропрограммы"),
    new("G67", 12, "Отмена модального вызова макропрограммы"),
    new("G68", 16, "Поворот системы координат"),
    new("G68.1", 16, "Поворот системы координат в пространстве"),
    new("G68.2", 16, "Наклонная плоскость обработки"),
    new("G69", 16, "Отмена поворота системы координат"),
    new("G73", 9, "Цикл глубокого сверления с ломкой стружки"),
    new("G74", 9, "Цикл нарезания левой резьбы метчиком"),
    new("G76", 9, "Цикл чистового растачивания"),
    new("G80", 9, "Отмена постоянного цикла"),
    new("G81", 9, "Цикл сверления"),
    new("G82", 9, "Цикл сверления с паузой на дне"),
    new("G83", 9, "Цикл глубокого сверления с выводом"),
    new("G84", 9, "Цикл нарезания резьбы метчиком"),
    new("G85", 9, "Цикл растачивания"),
    new("G86", 9, "Цикл растачивания с остановом шпинделя"),
    new("G87", 9, "Цикл обратного растачивания"),
    new("G88", 9, "Цикл растачивания с ручным выводом"),
    new("G89", 9, "Цикл растачивания с паузой на дне"),
    new("G90", 3, "Абсолютные размеры"),
    new("G91", 3, "Размеры в приращениях"),
    new("G92", 0, "Установка системы координат детали"),
    new("G93", 5, "Подача обратно времени"),
    new("G94", 5, "Подача в минуту"),
    new("G95", 5, "Подача на оборот"),
    new("G96", 13, "Постоянная скорость резания"),
    new("G97", 13, "Отмена постоянной скорости резания"),
    new("G98", 10, "Возврат в начальную точку цикла"),
    new("G99", 10, "Возврат в точку R цикла"),
    new("G112", 21, "Полярная интерполяция (вариант записи)"),
    new("G113", 21, "Отмена полярной интерполяции (вариант записи)"),
    new("M0", NoGroup, "Останов программы"),
    new("M1", NoGroup, "Останов по выбору"),
    new("M2", NoGroup, "Конец программы"),
    new("M3", NoGroup, "Шпиндель по часовой стрелке"),
    new("M4", NoGroup, "Шпиндель против часовой стрелки"),
    new("M5", NoGroup, "Останов шпинделя"),
    new("M6", NoGroup, "Смена инструмента"),
    new("M7", NoGroup, "Охлаждение туманом"),
    new("M8", NoGroup, "Охлаждение включить"),
    new("M9", NoGroup, "Охлаждение выключить"),
    new("M19", NoGroup, "Ориентация шпинделя"),
    new("M29", NoGroup, "Жёсткое нарезание резьбы"),
    new("M30", NoGroup, "Конец программы с возвратом в начало"),
    new("M98", NoGroup, "Вызов подпрограммы"),
    new("M99", NoGroup, "Конец подпрограммы"),
  ];

  private static readonly Dictionary<string, FanucCode> ByCode = Table.ToDictionary(c => CommandCode.Normalize(c.Code), StringComparer.Ordinal);

  private static FanucArgument[] Axes(string meaning) =>
    new[] { "X", "Y", "Z", "A", "B", "C" }.Select(a => new FanucArgument(a, $"{meaning} по {a}")).ToArray();

  private static readonly FanucArgument[] CyclePosition =
  [
    new("X", "положение отверстия по X"),
    new("Y", "положение отверстия по Y"),
    new("Z", "дно отверстия"),
    new("R", "плоскость начала рабочей подачи"),
  ];

  private static readonly FanucArgument[] CycleTail =
  [
    new("F", "подача"),
    new("K", "число повторений"),
  ];

  private static readonly FanucArgument BottomDwell = new("P", "пауза на дне отверстия, мс", ArgumentUnit.Milliseconds);
  private static readonly FanucArgument Peck = new("Q", "глубина одного прохода");

  private static FanucArgument[] Cycle(params FanucArgument[] middle) => [.. CyclePosition, .. middle, .. CycleTail];

  /// <summary>
  /// Macro arguments: every letter except G, L, N, O and P. M is a macro argument too, but here it would be taken
  /// for an M code, so it is left out.
  /// </summary>
  private static readonly FanucArgument[] MacroArguments =
    "ABCDEFHIJKQRSTUVWXYZ".Select(c => new FanucArgument(c.ToString(), "аргумент макропрограммы")).ToArray();

  /// <summary>The arguments the codes are written with, after the programming manual; in priority order.</summary>
  private static readonly Dictionary<string, FanucArgument[]> ArgumentTable = new(StringComparer.Ordinal)
  {
    ["G4"] =
    [
      new("X", "время паузы, с", ArgumentUnit.Seconds),
      new("U", "время паузы, с", ArgumentUnit.Seconds),
      new("P", "время паузы, мс", ArgumentUnit.Milliseconds),
    ],
    ["G10"] =
    [
      new("L", "вид данных (смещение системы координат, коррекция инструмента)"),
      new("P", "номер системы координат или коррекции"),
      new("R", "значение коррекции"),
      .. Axes("значение"),
    ],
    ["G27"] = Axes("референтная точка"),
    ["G28"] = Axes("промежуточная точка"),
    ["G29"] = Axes("точка назначения"),
    ["G30"] = [new("P", "номер референтной точки (2–4)"), .. Axes("промежуточная точка")],
    ["G30.1"] = Axes("промежуточная точка"),
    ["G31"] = [.. Axes("конечная точка"), new("F", "подача")],
    ["G33"] = [new("Z", "конец резьбы"), new("F", "шаг резьбы")],
    ["G37"] = [new("X", "точка измерения по X"), new("Y", "точка измерения по Y"), new("Z", "точка измерения по Z")],
    ["G41"] = [new("D", "номер коррекции на радиус")],
    ["G42"] = [new("D", "номер коррекции на радиус")],
    ["G43"] = [new("H", "номер коррекции на длину"), new("Z", "перемещение по Z")],
    ["G43.4"] = [new("H", "номер коррекции на длину")],
    ["G43.5"] = [new("H", "номер коррекции на длину")],
    ["G44"] = [new("H", "номер коррекции на длину"), new("Z", "перемещение по Z")],
    ["G51"] =
    [
      new("X", "центр масштабирования по X"), new("Y", "центр масштабирования по Y"), new("Z", "центр масштабирования по Z"),
      new("P", "коэффициент масштаба"),
      new("I", "коэффициент масштаба по X"), new("J", "коэффициент масштаба по Y"), new("K", "коэффициент масштаба по Z"),
    ],
    ["G52"] = Axes("смещение локальной системы координат"),
    ["G53"] = Axes("координата станка"),
    ["G54.1"] = [new("P", "номер дополнительной системы координат")],
    ["G65"] = [new("P", "номер макропрограммы"), new("L", "число повторений"), .. MacroArguments],
    ["G66"] = [new("P", "номер макропрограммы"), new("L", "число повторений"), .. MacroArguments],
    ["G68"] =
    [
      new("X", "центр поворота по X"), new("Y", "центр поворота по Y"), new("Z", "центр поворота по Z"),
      new("I", "ось поворота по X"), new("J", "ось поворота по Y"), new("K", "ось поворота по Z"),
      new("R", "угол поворота"),
    ],
    ["G68.1"] =
    [
      new("X", "центр поворота по X"), new("Y", "центр поворота по Y"), new("Z", "центр поворота по Z"),
      new("I", "ось поворота по X"), new("J", "ось поворота по Y"), new("K", "ось поворота по Z"),
      new("R", "угол поворота"),
    ],
    ["G68.2"] =
    [
      new("X", "начало наклонной плоскости по X"), new("Y", "начало наклонной плоскости по Y"),
      new("Z", "начало наклонной плоскости по Z"),
      new("I", "первый угол поворота"), new("J", "второй угол поворота"), new("K", "третий угол поворота"),
    ],
    ["G73"] = Cycle(Peck),
    ["G74"] = Cycle(BottomDwell),
    ["G76"] = Cycle(new FanucArgument("Q", "отвод от стенки на дне"), BottomDwell),
    ["G81"] = Cycle(),
    ["G82"] = Cycle(BottomDwell),
    ["G83"] = Cycle(Peck),
    ["G84"] = Cycle(BottomDwell),
    ["G85"] = Cycle(),
    ["G86"] = Cycle(),
    ["G87"] = Cycle(new FanucArgument("Q", "отвод от стенки на дне"), BottomDwell),
    ["G88"] = Cycle(BottomDwell),
    ["G89"] = Cycle(BottomDwell),
    ["G92"] = Axes("новая координата"),
    ["G96"] = [new("S", "скорость резания, м/мин")],
    ["G97"] = [new("S", "частота вращения шпинделя, об/мин")],
    ["M98"] = [new("P", "номер подпрограммы"), new("L", "число повторений")],
    ["M99"] = [new("P", "номер кадра возврата")],
  };

  /// <summary>The arguments a code is written with, in priority order; empty when the table has none.</summary>
  public static IReadOnlyList<FanucArgument> ArgumentsOf(string code) =>
    ArgumentTable.GetValueOrDefault(CommandCode.Normalize(code)) ?? [];

  /// <summary>Codes that have arguments in the table, for the tests.</summary>
  public static IEnumerable<string> CodesWithArguments => ArgumentTable.Keys;

  /// <summary>Every code of the table.</summary>
  public static IReadOnlyCollection<FanucCode> All => ByCode.Values;

  /// <summary>Returns a code of the table, or <c>null</c>.</summary>
  public static FanucCode? Find(string code) => ByCode.GetValueOrDefault(CommandCode.Normalize(code));

  /// <summary>Returns the group of a G code, or <see cref="NoGroup"/>.</summary>
  public static int GroupOf(string code) => Find(code)?.Group ?? NoGroup;

  /// <summary>Returns the name of a group for the command tree.</summary>
  public static string GroupName(int group) => GroupNames.GetValueOrDefault(group) ?? "без группы";
}
