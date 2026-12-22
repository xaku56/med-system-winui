using System.IO.Compression;
using System.Xml.Linq;
using MedSystem.Core;
using MedSystem.Core.Models;
using MedSystem.Data;
using MedSystem.Data.Repositories;
using Microsoft.Data.Sqlite;

public static class StudentImportChecks
{
    public static void Run()
    {
        var original = Db.DbPath;
        Db.DbPath = Path.Combine(Path.GetDirectoryName(original)!, $"import-{Guid.NewGuid():N}.db");
        try
        {
            DatabaseInitializer.Initialize();
            Verify();
        }
        finally
        {
            Db.DbPath = original;
        }
    }

    private static void Verify()
    {
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        XElement P(params string[] runs) => new(w + "p", runs.Select(t => new XElement(w + "r", new XElement(w + "t", t))));
        XElement Cell(params XElement[] paragraphs) => new(w + "tc", paragraphs);
        XElement Row(params XElement[] cells) => new(w + "tr", cells);
        XElement TextRow(params string[] values) => Row(values.Select(v => Cell(P(v))).ToArray());
        var address = new string('я', 280);
        var merged = Cell(P("Груп", "па  ", "52 ТЕСТ"));
        merged.AddFirst(new XElement(w + "tcPr", new XElement(w + "gridSpan", new XAttribute(w + "val", 4))));
        var table = new XElement(w + "tbl",
            Row(merged),
            Row(Cell(P("Место жительства", " студента")), Cell(P("ФИО ", "студента")), Cell(P("Мать (ФИО)")), Cell(P("СНИЛС"))),
            Row(Cell(P("Город"), P(address)), Cell(P("Пример", "ова Ада")), Cell(P("Пропустить")), Cell(P("000"))),
            TextRow("Дом", "Примерова Ада", "", ""),
            TextRow("", "Образцова Ева", "", ""),
            TextRow("", "", "", ""));
        StudentRoster Parse(params XElement[] body)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            using (var part = zip.CreateEntry("word/document.xml").Open())
                new XDocument(new XElement(w + "document", new XElement(w + "body", body))).Save(part);
            stream.Position = 0;
            return StudentDocxReader.Read(stream);
        }
        var roster = Parse(table);
        Check(roster.GroupName == "52 ТЕСТ" && roster.Students.Count == 3, "group heading and variable row count");
        Check(roster.Students[0].Address == "Город " + address && roster.Students[0].LastName == "Примерова",
            "long address, paragraphs, runs and reordered columns");
        Check(roster.IgnoredColumns.SequenceEqual(["Мать (ФИО)", "СНИЛС"]) &&
            roster.Students.All(s => s.Oms == ""), "guardian and unsupported identifiers stay out of student fields");
        var alternate = Parse(P("Список студентов группы: АБ-17"), new XElement(w + "tbl",
            TextRow("Имя", "Дата рождения", "Фамилия", "Полис ОМС", "Группа здоровья"),
            TextRow("Ада", "01.01.2000", "Примерова", "1234567890123456", "Вторая")));
        Check(alternate.GroupName == "АБ-17" && alternate.Students.Single() is
            { FirstName: "Ада", LastName: "Примерова", BirthDate: "01.01.2000", Oms: "1234567890123456", HealthGroup: "Вторая" },
            "separate name columns and optional card data");
        var manual = Parse(new XElement(w + "tbl", TextRow("Ф.И.О."), TextRow("Примерова Ада")));
        Check(manual.GroupName == "" && !new StudentImport(manual).CanSave, "missing group requires preview choice");

        Check(GroupRepository.Insert("52 Тест"), "existing group");
        var group = GroupRepository.GetAll().Single();
        var preview = new StudentImport(roster);
        var first = preview.Rows[0];
        var second = preview.Rows[1];
        var third = preview.Rows[2];
        Check(first.Included && !second.Included && third.Included, "duplicate inside roster");
        preview.Include(first, false);
        Check(!first.Included && second.Included, "exclude first copy and choose second");
        preview.Include(first, true);
        third.Student.FirstName = "!";
        preview.Refresh();
        Check(!preview.CanSave, "editing invalid field updates preview");
        preview.Include(third, false);
        Check(preview.CanSave && preview.Save() == 1, "exclude invalid and batch insert");
        Check(GroupRepository.GetAll().Count == 1 &&
            StudentRepository.GetPage(new() { GroupId = group.Id }).Items.Single().Address == "Город " + address,
            "reuse existing group and preserve entire address");

        var repeat = new StudentImport(Parse(table));
        Check(!repeat.Rows[0].Included && !repeat.Rows[1].Included && repeat.Rows[2].Included,
            "defaults on repeated import");
        repeat.Include(repeat.Rows[0], true);
        Check(repeat.Rows[0].Included && repeat.Rows[0].Status.Contains("Совпадение"), "allow deliberate namesake");
        repeat.GroupName = "77-Б";
        repeat.Refresh();
        Check(repeat.Rows[0].Included && !repeat.Rows[1].Included, "changed target recalculates internal matches");
        repeat.GroupName = group.Name;
        repeat.Refresh();
        Check(!repeat.Rows[0].Included, "changing identity invalidates previous consent");
        repeat.Rows[0].Student.LastName = "Новая";
        repeat.Refresh();
        Check(repeat.Rows[0].Included, "editing name recalculates matches");
        repeat.Rows[0].Student.LastName = "Примерова";
        repeat.Refresh();
        repeat.Include(repeat.Rows[0], true);
        repeat.Include(repeat.Rows[2], false);
        Check(repeat.Save() == 1 && GroupRepository.GetStudentCount(group.Id) == 2, "save deliberate namesake");
        Expect<InvalidOperationException>(() => repeat.Save(), "same confirmed batch cannot be submitted twice");
        Check(GroupRepository.GetStudentCount(group.Id) == 2, "repeat batch writes no rows");

        var atomic = new StudentImport(Parse(table)) { GroupName = "Новая группа" };
        atomic.Refresh();
        using (var conn = Db.Open())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TRIGGER import_failure BEFORE INSERT ON students WHEN NEW.last_name = 'Образцова'
                BEGIN SELECT RAISE(ABORT, 'fixture'); END;
                """;
            cmd.ExecuteNonQuery();
        }
        Expect<SqliteException>(() => atomic.Save(), "database failure after first insertion");
        Check(GroupRepository.GetAll().Count == 1 && StudentRepository.GetPage(new()).TotalCount == 2,
            "entire batch and new group rolled back");
        GroupRepository.ArchiveWithStudents(group.Id, "Выпуск");
        var successor = new StudentImport(manual) { GroupName = group.Name };
        successor.Refresh();
        Check(successor.Rows.Single().Included && successor.Save() == 1, "same group name can be reused after graduation");
        var active = GroupRepository.GetAll().Single();
        Check(active.Id != group.Id && GroupRepository.GetAll(archived: true).Single().Id == group.Id,
            "archived group stays archived");
        var sameName = new StudentImport(manual) { GroupName = group.Name };
        sameName.Refresh();
        Check(!sameName.Rows.Single().Included, "match uses the new active group");
        sameName.Rows.Single().Student.FirstName = "Ева";
        sameName.Refresh();
        Check(sameName.Save() == 1 && GroupRepository.GetStudentCount(active.Id) == 2,
            "existing active group wins over archived group with same name");
        var crossGroup = new StudentImport(alternate);
        StudentRepository.Insert(new Student
        {
            GroupId = group.Id, LastName = "Другая", FirstName = "Имя", Oms = alternate.Students.Single().Oms,
        });
        Expect<InvalidOperationException>(() => crossGroup.Save(), "concurrent OMS match requires review");
        Check(!crossGroup.Rows.Single().Included && GroupRepository.GetAll().Count == 1, "new match detected before write");

        VerifyNewFormats(w, Parse);
    }

    private static void VerifyNewFormats(XNamespace w, Func<XElement[], StudentRoster> parse)
    {
        XElement Run(string text, bool strike = false, string? color = null, string? highlight = null)
        {
            var rPr = new XElement(w + "rPr");
            if (strike) rPr.Add(new XElement(w + "strike"));
            if (color != null) rPr.Add(new XElement(w + "color", new XAttribute(w + "val", color)));
            if (highlight != null) rPr.Add(new XElement(w + "highlight", new XAttribute(w + "val", highlight)));
            return new XElement(w + "r", rPr.HasElements ? rPr : null, new XElement(w + "t", text));
        }
        XElement P(params XElement[] runs) => new(w + "p", runs);
        XElement PText(string text, bool strike = false, string? color = null, string? highlight = null) => P(Run(text, strike, color, highlight));
        XElement Cell(params XElement[] paragraphs) => new(w + "tc", paragraphs);
        XElement Row(params XElement[] cells) => new(w + "tr", cells);
        XElement TextRow(params string[] values) => Row(values.Select(v => Cell(PText(v))).ToArray());

        // Формат 1: несколько групп в одном файле (таблицы + нетабличный список, зачёркнутые и выбывшие).
        var footerCell = Cell(PText("Приказ о зачислении 247/у от 17.08.2026"));
        footerCell.AddFirst(new XElement(w + "tcPr", new XElement(w + "gridSpan", new XAttribute(w + "val", 5))));

        var doc1 = parse([
            PText("СПИСКИ ГРУПП"),
            PText("29.02.11 Полиграфическое производство"),
            PText("11 пп, 21пп, 31пп"),
            PText("Группа 11пп"),
            PText("Классный руководитель: Тестова Мария Ивановна"),
            PText("Кол-во человек: 22"),
            new XElement(w + "tbl",
                TextRow("№п/п", "Прописка", "Дата рождения", "ФИО обучающегося", "Примечание"),
                TextRow("1.", "Г.Примерск", "09.03.2011", "Альфанова Алина Петровна", ""),
                Row(
                    Cell(PText("")),
                    Cell(PText("Г.Примерск", strike: true)),
                    Cell(PText("12.02.2008", strike: true)),
                    Cell(PText("Выбылова Ольга Ивановна", strike: true)),
                    Cell(PText("Отч пр№330/у от28.09.26"))),
                Row(
                    Cell(PText("")),
                    Cell(PText("Г.Образцовск", strike: true, color: "00B0F0")),
                    Cell(PText("14.09.2009", strike: true, color: "00B0F0")),
                    Cell(PText("Отпускная Кира Олеговна", strike: true, color: "00B0F0")),
                    Cell(PText("Академ.пр№397/у от 29.10.26"))),
                Row(footerCell)),
            PText("Группа 21 ГД (54.01.20)"),
            PText("Классный руководитель: Примерова Дарья Сергеевна"),
            new XElement(w + "tbl",
                TextRow("№", "Прописка", "Снилс", "Дата рождения", "ФИО студента", "Примечание"),
                TextRow("1.", "г.Образцовск", "000-000-000 01", "03.07.2009", "Бетанова Вера Андреевна", "")),
            PText("Группа 22 ГДК (54.01.20)"),
            PText("Классный руководитель: Образцова Елена Павловна"),
            PText("Свободные места бюджет: 0"),
            PText("1. Гаммова Диана Сергеевна перев.из 31арх пр№337/у от 30.09.26 Примерск 23.08.2008гр"),
            P(Run("2. Дельтова Валерия "), Run("(Вера)", strike: true), Run(" Николаевна см.им.пр№288/у от 04.09.26")),
            PText("Епсилонова Анна Игоревна отч перев.пр№296/у от 07.09.26", strike: true),
            PText("Дзетова Антонина Петровна отч. пр№232 от 09.07.26"),
            PText("18.")
        ]);

        Check(doc1.GroupName == "", "multi-group file leaves single GroupName empty");
        Check(doc1.Students.Count == 8, $"doc1 expected 8 students, got {doc1.Students.Count}");
        Check(doc1.Students[0] is { GroupName: "11 ПП", LastName: "Альфанова", FirstName: "Алина", MiddleName: "Петровна", Address: "Г.Примерск", BirthDate: "09.03.2011" },
            "doc1 table student fields and unified group name");
        Check(doc1.Students[3] is { GroupName: "21 ГД", LastName: "Бетанова", BirthDate: "03.07.2009" },
            "doc1 strips specialty code in parentheses");
        Check(doc1.Students[4] is { GroupName: "22 ГДК", LastName: "Гаммова", FirstName: "Диана", MiddleName: "Сергеевна", Address: "Примерск", BirthDate: "23.08.2008" },
            "doc1 list student extracts name, address and birth date");
        Check(doc1.Students[5] is { GroupName: "22 ГДК", LastName: "Дельтова", FirstName: "Валерия", MiddleName: "Николаевна" },
            "doc1 list student removes struck parenthetical name");

        // Существующая в БД группа «11 ПП» должна сопоставиться с «11пп» без создания дубликата.
        Check(GroupRepository.Insert("11 ПП"), "seed existing group with space and uppercase");
        var groupsBefore = GroupRepository.GetAll().Count;

        var preview1 = new StudentImport(doc1);
        Check(preview1.IsMultiGroup, "doc1 detected as multi-group");
        Check(preview1.Rows[0].Included && !preview1.Rows[1].Included && !preview1.Rows[2].Included,
            "doc1 inactive table rows excluded by default");
        Check(preview1.Rows[1].Status.Contains("Выбыл / отчислен") && preview1.Rows[2].Status.Contains("Академотпуск"),
            "doc1 inactive reasons shown in status");
        Check(preview1.Rows[3].Included && preview1.Rows[4].Included && preview1.Rows[5].Included,
            "doc1 active list rows included");
        Check(!preview1.Rows[6].Included && !preview1.Rows[7].Included,
            "doc1 inactive list rows excluded by default");
        Check(preview1.CanSave && preview1.SelectedGroupCount == 3, "doc1 ready to save 3 groups");

        // Оператор может вручную включить выбывшего, если нужно.
        preview1.Include(preview1.Rows[1], true);
        Check(preview1.Rows[1].Included, "inactive row can be re-included manually");
        preview1.Include(preview1.Rows[1], false);

        Check(preview1.Save() == 4, "doc1 saves 4 active students across 3 groups");
        Check(GroupRepository.GetAll().Count == groupsBefore + 2,
            "11пп reused existing '11 ПП' group; only 21 ГД and 22 ГДК created");

        // Формат 2: строительное отделение («11г –группа ...», нумерация в ФИО, Дата/Датарожде, цветные выбывшие).
        var doc2 = parse([
            PText("11г –группа 08.02.08 Монтаж и эксплуатация оборудования и систем газоснабжения"),
            new XElement(w + "tbl",
                TextRow("Прописка", "Дата", "фио", "Приказ о зачисление", "Приказ об отчисление", "договор"),
                TextRow("Прим. обл.", "18.12.2009", "1. Первый Андрей Алексеевич", "247/у от 17.08.2026", "", ""),
                TextRow("Тестовая обл.", "03,04,2008", "2. Вторая Нина Александровна", "343/у", "", ""),
                TextRow("Учебная обл", "27.092010", "3. Третья Кристина Евгеньевна", "247/у от 17.08.2026", "", ""),
                Row(
                    Cell(PText("Г. Примерск", color: "0070C0")),
                    Cell(PText("13.04.2008", color: "0070C0")),
                    Cell(PText("Выбывший Данила Владимирович", color: "0070C0")),
                    Cell(PText("247/у от 17.08.2026", color: "0070C0")),
                    Cell(PText("334/у 30.09.2026", color: "0070C0")),
                    Cell(PText(""))),
                Row(
                    Cell(PText("Г. Примерск", color: "0070C0")),
                    Cell(PText("27.06.2008", color: "0070C0")),
                    Cell(PText("Цветная Милена Александровна", color: "0070C0")),
                    Cell(PText("11.09.2025г №368/у", color: "0070C0")),
                    Cell(PText("")),
                    Cell(PText(""))),
                Row(
                    Cell(PText("с.Тестовое", color: "548235")),
                    Cell(PText("12.06.2004", color: "548235")),
                    Cell(PText("Учебная Полина Владимировна", color: "548235")),
                    Cell(PText("343/у", color: "548235")),
                    Cell(PText("АО 321/у 25.08.2025", color: "548235")),
                    Cell(PText("")))),
            PText("41г –группа 08.02.08 Монтаж и эксплуатация оборудования и систем газоснабжения"),
            new XElement(w + "tbl",
                TextRow("Прописка", "Датарожде", "фио", "Приказ о зачисление", "Приказ об отчисление", "договор"),
                TextRow("г. Примерск", "28.08.2007", "1. Четвертый Матвей Александрович", "212/у", "", ""))
        ]);

        Check(doc2.Students.Count == 7, $"doc2 expected 7 students, got {doc2.Students.Count}");
        Check(doc2.Students[0] is { GroupName: "11 Г", LastName: "Первый", FirstName: "Андрей", MiddleName: "Алексеевич", Address: "Прим. обл.", BirthDate: "18.12.2009" },
            "doc2 strips leading number from FIO and formats '<code > -группа' to unified style");
        Check(doc2.Students[1].BirthDate == "03.04.2008" && doc2.Students[2].BirthDate == "27.09.2010",
            "doc2 normalizes comma and missing-dot dates");
        Check(doc2.Students[6] is { GroupName: "41 Г", LastName: "Четвертый", BirthDate: "28.08.2007" },
            "doc2 handles 'Датарожде' header typo and unified group style");

        var preview2 = new StudentImport(doc2);
        Check(preview2.IsMultiGroup, "doc2 detected as multi-group");
        Check(preview2.Rows[0].Included && preview2.Rows[1].Included && preview2.Rows[2].Included && preview2.Rows[6].Included,
            "doc2 active rows included");
        Check(!preview2.Rows[3].Included && !preview2.Rows[4].Included && !preview2.Rows[5].Included,
            "doc2 colored/dismissed/academic-leave rows excluded by default");
        Check(preview2.Rows[5].Status.Contains("Академотпуск"), "doc2 AO detected as academic leave");
        Check(preview2.Save() == 4, "doc2 saves 4 active students across 2 groups");

        // Сортировка предпросмотра по группам и безопасный массовый выбор IncludeMany (не включает выбывших, дубликаты и ошибки).
        var unsorted = parse([
            PText("Группа 21ид"),
            new XElement(w + "tbl", TextRow("ФИО"), TextRow("Второв Иван")),
            PText("Группа 11-ак"),
            new XElement(w + "tbl",
                TextRow("ФИО", "Дата рождения", "Примечание"),
                TextRow("Первов Петр", "01.01.2010", ""),
                TextRow("Первов Петр", "01.01.2010", ""),
                Row(Cell(PText("Выбывший Олег", strike: true)), Cell(PText("01.01.2010", strike: true)), Cell(PText("Отч"))),
                TextRow("Ошибочный Иван", "99.99.2010", ""))
        ]);
        var sortedPreview = new StudentImport(unsorted);
        Check(sortedPreview.Rows[0].Student.GroupName == "11 АК" && sortedPreview.Rows[4].Student.GroupName == "21 ИД",
            "multi-group preview sorted and formatted to unified group style");
        var group11Ak = sortedPreview.Rows.Where(r => r.Student.GroupName == "11 АК").ToList();
        sortedPreview.IncludeMany(group11Ak, false);
        Check(group11Ak.All(r => !r.Included), "IncludeMany clears entire group");
        sortedPreview.IncludeMany(group11Ak, true);
        Check(group11Ak[0].Included && !group11Ak[1].Included && !group11Ak[2].Included && !group11Ak[3].Included,
            "IncludeMany includes only eligible rows, skipping duplicate, inactive and invalid rows");

        // Формат 3 (архитектурное/дизайнерское отделение): пометки в ФИО (*, 11 кл., бюдж, ком, перевод на бюджет),
        // жёлтая заливка выбывших без зачёркивания, переводы в примечании («В 23гдк»), «В ак отп» / «Выход из акад отп».
        var doc3 = parse([
            PText("Группа 31 АРХ (07.02.01)"),
            new XElement(w + "tbl",
                TextRow("№", "Прописка", "Дата рождения", "ФИО студента", "Примечание"),
                TextRow("1.", "Примерск", "15.09.2009", "Звездова Мария Исаевна*", "пр. 308/у от 15.08.25"),
                TextRow("2.", "Примерск", "03.11.2009", "Примерский Никита Денисович бюдж(пр. 268/у от 28.08.2026)", ""),
                TextRow("3.", "Образцовск", "01.11.2007", "Классов Тимур Арамович (ком) 11 кл.", ""),
                TextRow("4.", "Примерск", "12.01.2009", "Веригова Анна Артуровна ком", ""),
                TextRow("5.", "Образцовск", "27.04.2007", "Тестовый Данила Андреевич перевод на бюджет 27.11.24", ""),
                TextRow("6.", "Примерск", "30.07.2008", "Составной Вадим Васиф оглы", ""),
                Row(
                    Cell(PText("7.")),
                    Cell(PText("Примерск")),
                    Cell(PText("13.10.2006")),
                    Cell(P(Run("Частичная Дарья "), Run("Дмитриевна", highlight: "cyan"), Run(" 11 кл. (ком)"))),
                    Cell(PText(""))),
                TextRow("8.", "Примерск", "13.08.2008", "Вернувшаяся Светлана Михайловна", "из акад.отп 274/у от 31.08.2026"),
                TextRow("9.", "Образцовск", "18.02.2009", "Вышедший Тимофей Дмитриевич", "Выход из акад отп"),
                Row(
                    Cell(PText("")),
                    Cell(PText("Примерск")),
                    Cell(PText("07.06.2008")),
                    Cell(PText("Летняя Елизавета Андреевна*", color: "FF0000")),
                    Cell(PText("В ак отп с 28.09.26"))),
                Row(
                    Cell(PText("")),
                    Cell(PText("Примерск", color: "FF0000")),
                    Cell(PText("09.06.2006", color: "FF0000")),
                    Cell(PText("Фамильная (Прежняя) Ирина Андреевна", color: "FF0000")),
                    Cell(PText("Акад.отпуск пр. 72/у 16.03.26"))),
                Row(
                    Cell(PText("")),
                    Cell(PText("Примерск", highlight: "yellow")),
                    Cell(PText("23.08.2008", highlight: "yellow")),
                    Cell(PText("Весенняя Сабина Олеговна", highlight: "yellow")),
                    Cell(PText("В 23гдк 337/у от 30.09.26"))),
                Row(
                    Cell(PText("")),
                    Cell(PText("Тестоград", highlight: "yellow")),
                    Cell(PText("26.10.2007", highlight: "yellow")),
                    Cell(PText("Выделенная Мария Вячеславовна", highlight: "yellow")),
                    Cell(PText(""))))
        ]);

        Check(doc3.Students.Count == 13, $"doc3 expected 13 students, got {doc3.Students.Count}");
        Check(doc3.Students[0] is { LastName: "Звездова", FirstName: "Мария", MiddleName: "Исаевна" }, "doc3 strips asterisk from name");
        Check(doc3.Students[1] is { LastName: "Примерский", FirstName: "Никита", MiddleName: "Денисович" }, "doc3 strips budget and order tail");
        Check(doc3.Students[2] is { LastName: "Классов", FirstName: "Тимур", MiddleName: "Арамович" }, "doc3 strips (ком) and 11 кл.");
        Check(doc3.Students[3] is { LastName: "Веригова", FirstName: "Анна", MiddleName: "Артуровна" }, "doc3 strips trailing ком");
        Check(doc3.Students[4] is { LastName: "Тестовый", FirstName: "Данила", MiddleName: "Андреевич" }, "doc3 strips перевод на бюджет tail");
        Check(doc3.Students[5] is { LastName: "Составной", FirstName: "Вадим", MiddleName: "Васиф оглы" }, "doc3 preserves compound patronymic оглы");
        Check(doc3.Students[6] is { LastName: "Частичная", FirstName: "Дарья", MiddleName: "Дмитриевна" }, "doc3 preserves numbered student with partial highlight");
        Check(doc3.Students[10] is { LastName: "Фамильная", FirstName: "Ирина", MiddleName: "Андреевна" }, "doc3 strips former surname in parentheses");

        var preview3 = new StudentImport(doc3);
        Check(preview3.Rows.Take(9).All(r => r.Included && r.Error.Length == 0),
            "doc3 active students including returns from academic leave pass validation and stay included");
        Check(!preview3.Rows[9].Included && preview3.Rows[9].Status.Contains("Академотпуск"),
            "doc3 'В ак отп' detected as academic leave");
        Check(!preview3.Rows[10].Included && preview3.Rows[10].Status.Contains("Академотпуск"),
            "doc3 'Акад.отпуск' detected as academic leave");
        Check(!preview3.Rows[11].Included && preview3.Rows[11].Status.Contains("Выбыл / отчислен"),
            "doc3 yellow-highlighted transfer-out row excluded");
        Check(!preview3.Rows[12].Included && preview3.Rows[12].Status.Contains("Выбыл / отчислен"),
            "doc3 yellow-highlighted unnumbered row without note excluded");
        Check(preview3.CanSave && preview3.Save() == 9, "doc3 saves all 9 active students cleanly");
    }

    private static void Check(bool condition, string scenario)
    {
        if (!condition) throw new InvalidOperationException($"FAILED student import: {scenario}");
    }

    private static void Expect<T>(Action action, string scenario) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new InvalidOperationException($"FAILED student import: {scenario}");
    }
}
