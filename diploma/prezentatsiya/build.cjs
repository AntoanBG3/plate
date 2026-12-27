// Builds the slides for the diploma defence: diploma/dist/<name>_Presentation.pptx.
//
//   cd diploma/prezentatsiya && npm install && npm run build
//
// The numbers are those of the worked example in chapters 2 and 3 (WorkedExampleTests), and the pictures are the ones in
// ../screenshots. The names on the first slide come from ../zapiska/title-page.local.json, which stays out of git.
const fs = require("node:fs");
const path = require("node:path");
const JSZip = require("jszip");
const pptxgen = require("pptxgenjs");

const root = path.resolve(__dirname, "..");
const screenshot = name => path.join(root, "screenshots", name + ".png");
const local = path.join(root, "zapiska", "title-page.local.json");
const person = JSON.parse(fs.readFileSync(fs.existsSync(local) ? local : path.join(root, "zapiska", "title-page.example.json"), "utf8"));

// The app's light theme (wwwroot/css/tokens.css), with its dark-mode orange for the dark slides.
const THEME = {
    name: "Plate",
    colors: {
        dk1: "1D1D1F", lt1: "FFFFFF", dk2: "65656A", lt2: "F5F5F7",
        accent1: "C84A12", accent2: "FF6A2B", accent3: "257DE0", accent4: "00A383", accent5: "F8E6DE", accent6: "DCDCE0",
        hlink: "B23C0B", folHlink: "65656A",
    },
};
const W = 13.333, H = 7.5, M = 0.7;

const pres = new pptxgen();
pres.layout = "LAYOUT_WIDE";
pres.theme = { headFontFace: "Calibri", bodyFontFace: "Calibri" };
pres.title = "Система за проследяване на тренировки и хранене с интелигентен анализ";
pres.author = person.student;
const C = pres.SchemeColor;
const INK = C.text1, GREY = C.text2, WHITE = C.background1, PAGE = C.background2;
const ORANGE = C.accent1, BRIGHT = C.accent2, BLUE = C.accent3, GREEN = C.accent4, SOFT = C.accent5, LINE = C.accent6;

// --- Layouts -------------------------------------------------------------------------------------------------------

const TITLE_BOX = { x: M, y: 0.5, w: W - 2 * M, h: 0.95 };
pres.defineSlideMaster({
    title: "Съдържание",
    background: { color: PAGE },
    objects: [
        { placeholder: { options: { name: "title", type: "title", ...TITLE_BOX, margin: 0, fontSize: 34, bold: true, color: INK, align: "left", valign: "middle" }, text: "" } },
    ],
    slideNumber: { x: W - M - 0.6, y: H - 0.42, w: 0.6, h: 0.25, align: "right", fontSize: 11, color: GREY, margin: 0 },
});
pres.defineSlideMaster({
    title: "Тъмен",
    background: { color: INK },
    objects: [
        { placeholder: { options: { name: "title", type: "title", x: M, y: 1.55, w: 7.4, h: 2.5, margin: 0, fontSize: 40, bold: true, color: WHITE, align: "left", valign: "top" }, text: "" } },
    ],
});
pres.defineSlideMaster({
    title: "Тъмен с тясно заглавие",
    background: { color: INK },
    objects: [
        { placeholder: { options: { name: "title", type: "title", ...TITLE_BOX, margin: 0, fontSize: 34, bold: true, color: WHITE, align: "left", valign: "middle" }, text: "" } },
    ],
});

// --- Building blocks -------------------------------------------------------------------------------------------------

function content(title, notes) {
    const s = pres.addSlide({ masterName: "Съдържание" });
    s.addText(title, { placeholder: "title" });
    s.addNotes(notes);
    return s;
}

const text = (s, value, o) => s.addText(value, { isTextBox: true, margin: 0, color: INK, fontSize: 16, align: "left", valign: "top", ...o });

const card = (s, x, y, w, h, o = {}) => s.addShape(pres.ShapeType.roundRect, {
    x, y, w, h, rectRadius: 0.16, fill: { color: o.fill ?? WHITE }, line: o.line ? { color: o.line, width: o.lineWidth ?? 1 } : undefined,
    shadow: o.flat ? undefined : { type: "outer", color: "000000", opacity: 0.08, blur: 10, offset: 2, angle: 90 },
    objectName: o.name ?? "Карта",
});

// A small weight plate, the deck's only ornament.
const disc = (s, x, y, d = 0.26, color = ORANGE) =>
    s.addShape(pres.ShapeType.donut, { x, y, w: d, h: d, fill: { color }, objectName: "Диск" });

// A phone, tablet or computer with a screenshot in it. `show` keeps only the top part of the picture; finish() rounds
// the pictures whose name starts with "Екран", and only their top corners when the device runs off the slide.
function device(s, name, alt, { x, y, w, ratio, show = 1, bezel = 0.07, radius = 0.09 }) {
    const h = w * ratio, seen = h * show, cut = show < 1;
    s.addShape(cut ? pres.ShapeType.round2SameRect : pres.ShapeType.roundRect, {
        x: x - bezel, y: y - bezel, w: w + 2 * bezel, h: seen + bezel * (cut ? 1 : 2),
        ...(cut ? {} : { rectRadius: radius * w + bezel }), fill: { color: INK },
        objectName: `Рамка${cut ? " горе" : ""}|${Math.round((radius * w + bezel) / Math.min(w + 2 * bezel, seen + bezel) * 100000)}`,
        shadow: { type: "outer", color: "000000", opacity: 0.18, blur: 14, offset: 4, angle: 90 },
    });
    s.addImage({
        path: screenshot(name), x, y, w, h: seen, altText: alt,
        ...(cut ? { sizing: { type: "crop", x: 0, y: 0, w, h: seen }, h } : {}),
        objectName: `Екран${cut ? " горе" : ""}|${Math.round(radius * w / Math.min(w, seen) * 100000)}`,
    });
}
const PHONE = 844 / 390, TABLET = 1180 / 820, COMPUTER = 800 / 1280;

const arrow = (s, x1, y1, x2, y2, o = {}) => s.addShape(pres.ShapeType.line, {
    x: Math.min(x1, x2), y: Math.min(y1, y2), w: Math.abs(x2 - x1), h: Math.abs(y2 - y1), flipH: x2 < x1, flipV: y2 < y1,
    line: { color: o.color ?? GREY, width: o.width ?? 1.75, endArrowType: o.plain ? "none" : "triangle", beginArrowType: o.both ? "triangle" : "none", dashType: o.dash ? "dash" : "solid" },
    objectName: "Връзка",
});

const AXIS = { catAxisLabelFontFace: "+mn-lt", valAxisLabelFontFace: "+mn-lt", catAxisLabelFontSize: 13, valAxisLabelFontSize: 13, catAxisLabelColor: GREY, valAxisLabelColor: GREY };

// --- 1. Title ----------------------------------------------------------------------------------------------------------

{
    const s = pres.addSlide({ masterName: "Тъмен" });
    s.addImage({ path: path.join(__dirname, "plate-dark.png"), x: 8.35, y: 0.75, w: 6, h: 6, altText: "Знакът на Plate: диск за щанга с отхапано парче", objectName: "Знак" });
    text(s, "ДИПЛОМЕН ПРОЕКТ", { x: M, y: 0.95, w: 7, h: 0.35, fontSize: 16, bold: true, color: BRIGHT, charSpacing: 2 });
    s.addText("Система за проследяване на тренировки и хранене с интелигентен анализ", { placeholder: "title" });
    text(s, "Уеб приложението Plate", { x: M, y: 4.1, w: 7, h: 0.4, fontSize: 20, color: LINE });
    text(s, [
        { text: "Изготвил: ", options: { color: LINE } }, { text: person.student, options: { bold: true, breakLine: true } },
        { text: "Ръководител: ", options: { color: LINE } }, { text: person.supervisor, options: { bold: true } },
    ], { x: M, y: 5.2, w: 7, h: 0.75, fontSize: 18, color: WHITE, paraSpaceAfter: 4 });
    text(s, `${person.school}, ${person.city}, ${person.year}`, { x: M, y: 6.3, w: 7, h: 0.55, fontSize: 14, color: LINE });
    s.addNotes(`Уважаема комисия, казвам се … и ще ви представя дипломния си проект: система за проследяване на тренировки и хранене с интелигентен анализ. Приложението се казва Plate. На английски думата означава и диск за щанга, и чиния, затова логото е диск с отхапано парче.`);
}

// --- 2. The problem ------------------------------------------------------------------------------------------------------

{
    const s = content("Нито едно от сравнените приложения не покрива всичко", `Сравних четири от водещите приложения. MyFitnessPal и Cronometer са силни в храненето, но тренировките там служат главно за изчисляване на калориите. Hevy е отличен дневник за силови тренировки, но няма хранителен дневник. MacroFactor преизчислява дневната нужда, но тренировките са в отделно платено приложение. Нито едно не е на български.

Ако попитат: сравнението е към 27 декември 2026 г. и източниците са в точка 2.1 от записката.`);
    const yes = { text: "Да", options: { bold: true, color: ORANGE } }, no = { text: "Не", options: { color: GREY } };
    const part = value => ({ text: value, options: { color: INK } });
    const head = value => ({ text: value, options: { bold: true, color: GREY, fontSize: 14, valign: "bottom" } });
    const name = value => ({ text: value, options: { bold: true, align: "left" } });
    const own = value => ({ text: value, options: { bold: true, color: WHITE, fill: { color: ORANGE }, ...(value === "Plate" ? { align: "left" } : {}) } });
    card(s, M, 1.7, W - 2 * M, 4.95);
    s.addTable([
        [head(""), head("Дневник на тренировките"), head("Дневник на храненето"), head("Адаптивна дневна нужда"), head("Програми от треньор"), head("Български език")],
        [name("MyFitnessPal"), part("Базов"), yes, no, no, no],
        [name("MacroFactor"), part("Отделно приложение"), yes, yes, no, no],
        [name("Cronometer"), part("Обща активност"), yes, no, no, no],
        [name("Hevy"), yes, no, no, part("Отделна платформа"), no],
        ["Plate", "Да", "Да", "Да", "Да", "Да"].map(own),
    ], {
        x: M + 0.25, y: 1.85, w: W - 2 * M - 0.5, colW: [1.833, 2.3, 1.8, 1.8, 2.2, 1.5], rowH: [0.8, 0.75, 0.75, 0.75, 0.75, 0.75],
        fontSize: 16, color: INK, align: "center", valign: "middle", border: { type: "none" }, objectName: "Сравнение",
    });
    text(s, "Състояние към 27.12.2026 г. Източниците са в т. 2.1 от записката.", { x: M, y: 6.8, w: 9, h: 0.3, fontSize: 12, color: GREY });
}

// --- 3. Goal --------------------------------------------------------------------------------------------------------------

{
    const s = content("Целта е дневник, който обяснява напредъка", `Целта е многопотребителско уеб приложение, в което човек води дневник на тренировките и храненето си, задава цел и получава обоснован анализ. Обектът е самото проследяване, а предметът е приложението.

Тезата ми е, че за надеждна оценка и прогноза не е нужен външен изкуствен интелект. Достатъчни са прозрачни математически методи, стига всички данни да са на едно място. Осемте задачи от увода са групирани в четирите етапа долу.`);
    const y = 1.7, h = 3.35;
    card(s, M, y, 5.3, h, { fill: ORANGE, name: "Цел" });
    text(s, "Цел", { x: M + 0.4, y: y + 0.35, w: 4.5, h: 0.35, fontSize: 16, bold: true, color: WHITE });
    text(s, "Уеб приложение с роли, в което потребителите водят дневник, задават лична цел и получават анализ, прогноза и примерно меню", { x: M + 0.4, y: y + 0.85, w: 4.5, h: 2.2, fontSize: 24, bold: true, color: WHITE });
    const x = M + 5.6, w = W - M - x;
    const small = (label, value, top, height) => {
        card(s, x, top, w, height);
        text(s, label, { x: x + 0.35, y: top, w: 1.3, h: height, bold: true, color: ORANGE, valign: "middle" });
        text(s, value, { x: x + 1.7, y: top, w: w - 2, h: height, valign: "middle" });
    };
    small("Обект", "Проследяването на активността, храненето и телесните показатели", y, 0.85);
    small("Предмет", "Уеб приложението Plate с автоматичен анализ и препоръки", y + 1.05, 0.85);
    small("Теза", "Прозрачни математически методи върху обединени данни са достатъчни за надеждна оценка и прогноза без външни услуги", y + 2.1, 1.25);
    text(s, "Осем задачи в четири етапа", { x: M, y: 5.35, w: 6, h: 0.35, bold: true });
    ["Проучване и изисквания", "Проектиране", "Реализация и сигурност", "Тестване"].forEach((label, i) => {
        const step = (W - 2 * M) / 4, left = M + i * step;
        if (i < 3) arrow(s, left + 0.62, 6.13, left + step - 0.12, 6.13, { color: LINE, plain: true });
        s.addText(String(i + 1), { shape: pres.ShapeType.ellipse, x: left, y: 5.88, w: 0.5, h: 0.5, margin: 0, align: "center", valign: "middle", bold: true, fontSize: 16, color: WHITE, fill: { color: INK }, objectName: "Етап" });
        text(s, label, { x: left, y: 6.5, w: step - 0.2, h: 0.35 });
    });
}

// --- 4. Roles ----------------------------------------------------------------------------------------------------------------

{
    const s = content("Всяка роля вижда само това, което ѝ трябва", `Системата има три роли. Потребителят вижда единствено своите данни. Треньорът създава програми и ги възлага по имейл, но потребителят сам решава дали да ги приеме. След това треньорът вижда само отговора и броя на завършените тренировки, а не храненето и теглото. Администраторът одобрява треньорите и поддържа общите каталози, като административният раздел се отключва с ключ за достъп.

Ако попитат как се проверява ролята: с [Authorize(Roles = …)] в контролерите. Който няма ролята, получава 404 и не разбира, че страницата съществува.`);
    const step = (W - 2 * M + 0.3) / 3;
    [
        ["Потребител", "Води дневник, следи напредъка си и приема или отказва програми", "today", "Екранът „Днес“ с дневните цели"],
        ["Треньор", "Възлага и коментира програми, но не вижда храненето и теглото", "program-people", "Екран на треньора с възложена програма и коментари"],
        ["Администратор", "Одобрява треньори, управлява потребителите и общите каталози", "users", "Административен екран със заявка за треньор"],
    ].forEach(([role, does, image, alt], i) => {
        const x = M + i * step, w = step - 0.3;
        disc(s, x, 1.78);
        text(s, role, { x: x + 0.4, y: 1.68, w: w - 0.4, h: 0.45, fontSize: 22, bold: true, valign: "middle" });
        text(s, does, { x, y: 2.22, w, h: 0.65, color: GREY });
        const pw = 2.75, top = 3.2;
        device(s, image, alt, { x: x + (w - pw) / 2, y: top, w: pw, ratio: PHONE, show: (H - top) / (pw * PHONE), radius: 0.07 });
    });
}

// --- 5. Architecture -----------------------------------------------------------------------------------------------------------

{
    const s = content("Изчисленията са отделени от уеб рамката и базата", `Архитектурата е многослойна. Заявката минава през проверката за достъп, стига до контролер, той извиква услуга, а услугата чете данните през Entity Framework Core. Всички формули са в отделен проект, Plate.Core, който не зависи нито от уеб рамката, нито от базата от данни.

Ползата е двойна: всяка формула се тества за милисекунди с предварително пресметнати числа, а при промяна на интерфейса или базата изчисленията остават същите.

Ако попитат защо PostgreSQL: свободна СУБД с търсене по сходство и поддръжка на JSON, а с EF Core кодът почти не зависи от нея.`);
    const box = (x, y, w, h, title, sub, o = {}) => {
        card(s, x, y, w, h, { fill: o.fill, name: title });
        text(s, [{ text: title, options: { bold: true, fontSize: 18, breakLine: true } }, { text: sub, options: { fontSize: 14, color: o.sub ?? GREY } }],
            { x: x + 0.08, y, w: w - 0.16, h, align: "center", valign: "middle", color: o.color ?? INK });
    };
    box(M, 2.55, 2.3, 1.7, "Браузър", "HTML, CSS, htmx\nи Chart.js");
    s.addShape(pres.ShapeType.roundRect, { x: 3.75, y: 1.7, w: 6.35, h: 2.95, rectRadius: 0.2, fill: { color: PAGE }, line: { color: GREY, width: 1.25, dashType: "dash" }, objectName: "Plate.Web" });
    text(s, "Plate.Web, ASP.NET Core MVC", { x: 4.0, y: 1.85, w: 5.8, h: 0.35, fontSize: 14, bold: true, color: GREY });
    box(4.0, 2.55, 1.75, 1.7, "Контролери", "и Razor изгледи");
    box(6.1, 2.55, 1.65, 1.7, "Услуги", "логика на приложението");
    box(8.1, 2.55, 1.75, 1.7, "EF Core", "филтър по потребител");
    box(10.9, 2.55, W - M - 10.9, 1.7, "PostgreSQL 18", "релационна СУБД");
    arrow(s, 3.05, 3.4, 3.95, 3.4, { both: true });
    arrow(s, 5.8, 3.4, 6.05, 3.4, { both: true }); arrow(s, 7.8, 3.4, 8.05, 3.4, { both: true }); arrow(s, 9.9, 3.4, 10.85, 3.4, { both: true });
    arrow(s, 6.925, 4.3, 6.925, 5.15, { color: ORANGE, width: 2.5 });
    text(s, "извикват", { x: 7.1, y: 4.74, w: 1.5, h: 0.3, fontSize: 14, color: ORANGE, bold: true });
    card(s, 3.75, 5.2, 6.35, 1.4, { fill: ORANGE, name: "Plate.Core" });
    text(s, [{ text: "Plate.Core", options: { bold: true, fontSize: 22, breakLine: true } }, { text: "Чисти функции: енергия, статистика, регресия, правила, меню", options: { fontSize: 16 } }],
        { x: 3.95, y: 5.2, w: 5.95, h: 1.4, align: "center", valign: "middle", color: WHITE });
    text(s, "Без база, мрежа и уеб рамка, затова всяка формула се проверява самостоятелно", { x: 10.4, y: 5.2, w: W - M - 10.4, h: 1.4, valign: "middle", color: GREY });
}

// --- 6. Database ----------------------------------------------------------------------------------------------------------------

{
    const s = content("Базата от данни е в трета нормална форма", `Базата е нормализирана до трета нормална форма. Около потребителя са четири групи таблици: профил и измервания, тренировки, хранене и програми. Например второстепенните мускули са в отделна таблица, а не в списък в колона.

Има и съзнателни отклонения. Дневникът на храненето пази копие на хранителните стойности към момента на записа. Ако утре някой поправи храната в каталога, записът от миналия вторник не бива да се променя.

Ако попитат за връзка „много към много“: ProgramAssignments между програми и потребители, с допълнителни колони за статус и дати.`);
    const cw = 3.55, ch = 2.0, xs = [M, M + cw + 1.3], ys = [1.7, 4.7];
    const cx = M + cw + 0.65, cy = (ys[0] + ys[1] + ch) / 2;
    const groups = [
        ["Профил и измервания", ["Profiles", "Bodyweights", "NutritionTargetDays"], 0, 0],
        ["Тренировки", ["Exercises, ExerciseMuscles", "Sessions, SessionExercises", "Sets"], 1, 0],
        ["Хранене", ["FoodItems", "FoodLog", "Recipes, RecipeIngredients"], 0, 1],
        ["Програми", ["Programs", "ProgramAssignments", "ProgramComments"], 1, 1],
    ];
    for (const [, , i, j] of groups) arrow(s, cx, cy, xs[i] + (i ? 0.1 : cw - 0.1), ys[j] + (j ? 0.1 : ch - 0.1), { plain: true, color: ORANGE, width: 2.5 });
    for (const [title, tables, i, j] of groups) {
        card(s, xs[i], ys[j], cw, ch, { name: title });
        text(s, title, { x: xs[i] + 0.3, y: ys[j] + 0.22, w: cw - 0.6, h: 0.4, fontSize: 18, bold: true });
        text(s, tables.map((t, k) => ({ text: t, options: { breakLine: k < tables.length - 1 } })), { x: xs[i] + 0.3, y: ys[j] + 0.75, w: cw - 0.6, h: 1.1, fontSize: 16, color: GREY, paraSpaceAfter: 4 });
    }
    s.addText("AspNetUsers", { shape: pres.ShapeType.roundRect, rectRadius: 0.22, x: cx - 1.0, y: cy - 0.24, w: 2.0, h: 0.48, margin: 0, align: "center", valign: "middle", fontSize: 15, bold: true, color: WHITE, fill: { color: ORANGE }, objectName: "Потребител" });
    const x = 9.6, w = W - M - x;
    text(s, "Нормализирано", { x, y: 1.85, w, h: 0.35, fontSize: 18, bold: true });
    text(s, "Второстепенните мускули са в отделна таблица ExerciseMuscles, а не в списък в колона.", { x, y: 2.27, w, h: 1.2, color: GREY });
    text(s, "Съзнателно отклонение", { x, y: 3.6, w, h: 0.35, fontSize: 18, bold: true });
    text(s, "FoodLog пази копие на хранителните стойности. Поправка в каталога не променя изминалите дни.", { x, y: 4.02, w, h: 1.2, color: GREY });
    text(s, "Изолация", { x, y: 5.35, w, h: 0.35, fontSize: 18, bold: true });
    text(s, "Глобален филтър ограничава всяка заявка до текущия потребител.", { x, y: 5.77, w, h: 1.0, color: GREY });
}

// --- 7. The diaries ----------------------------------------------------------------------------------------------------------------

{
    const s = content("Тренировките и храненето са на едно място", `Това са двата дневника. В тренировката приложението вече предлага 75 килограма, защото миналия път и трите серии са стигнали 8 повторения. Това е правилото за двойна прогресия. Ако в залата няма връзка, серията се пази в браузъра и се изпраща по-късно, без да се дублира.

В хранителния дневник калориите и макронутриентите се сумират автоматично и се сравняват с целта. След тренировката изразходваните калории се изчисляват според вида упражнение: сила, кардио или разтягане.

Ако попитат за формулата: MET × телесно тегло × часове.`);
    const points = [
        ["Предлага следващата тежест", "След три серии по 8 повторения тежестта се вдига с 2,5 кг"],
        ["Сумира автоматично", "Приетите калории и макронутриенти се сравняват с дневната цел"],
        ["Изчислява според вида", "Сила, кардио и разтягане имат различен разход на енергия"],
        ["Работи и без връзка", "Серията чака в браузъра и се записва точно веднъж"],
    ];
    points.forEach(([title, body], i) => {
        const y = 1.8 + i * 1.25;
        disc(s, M, y + 0.06);
        text(s, title, { x: M + 0.45, y, w: 3.9, h: 0.38, fontSize: 19, bold: true, valign: "middle" });
        text(s, body, { x: M + 0.45, y: y + 0.42, w: 3.85, h: 0.62, color: GREY });
    });
    const pw = 2.2, top = 1.8;
    [["workout", "Тренировка в ход с предложение за тежест"], ["food", "Дневник на храненето с макронутриентите"], ["workout-calories", "Обобщение с изразходваните калории"]].forEach(([image, alt], i) =>
        device(s, image, alt, { x: 5.4 + i * (pw + 0.28), y: top, w: pw, ratio: PHONE, radius: 0.08 }));
}

// --- 8. The analysis -----------------------------------------------------------------------------------------------------------------

{
    const s = content("От измереното тегло до целта за деня", `Това са основните изчисления за демонстрационния профил. От теглото и ръста се получава индексът на телесната маса. Базовият метаболизъм е по уравнението на Мифлин – Сан Жеор. Дневната нужда не е статична: приложението сравнява приетите калории с промяната на теглото и коригира оценката. Накрая от нуждата се изважда дефицитът за избрания темп.

Ако попитат къде е „интелигентното“: оценката се адаптира сама по данните на потребителя, прогнозата е регресия, препоръките са правила, а менюто е оптимизация. Няма обучаван модел и всяко число може да се провери на ръка.
Ако попитат за дефицита: изгладеното тегло 81,19 кг по 0,5 % на седмица по 7700 ккал, делено на 7 дни, е 447 ккал.
Ако попитат за адаптивната нужда: 70 % от старата оценка и 30 % от наблюдаваната за 21 дни.`);
    text(s, "Мъж на 21 г., 180 см, 80,70 кг, активен, цел 78 кг с темп 0,5 % на седмица", { x: M, y: 1.45, w: W - 2 * M, h: 0.35, fontSize: 18, color: GREY });
    const gap = 0.5, w = (W - 2 * M - 3 * gap) / 4, y = 2.2, h = 2.5;
    [
        ["ИТМ (BMI)", "24,9", "", "80,70 / 1,80²\nНормално тегло"],
        ["Базов метаболизъм", "1832", "ккал", "Мифлин – Сан Жеор:\nенергията в покой"],
        ["Дневна нужда", "2615", "ккал", "Преизчислена по храната\nи теглото за 21 дни"],
        ["Цел за деня", "2168", "ккал", "447 ккал под нуждата\nза избрания темп"],
    ].forEach(([label, value, unit, how], i) => {
        const x = M + i * (w + gap), last = i === 3;
        card(s, x, y, w, h, { fill: last ? ORANGE : WHITE, name: label });
        text(s, label, { x: x + 0.25, y: y + 0.22, w: w - 0.4, h: 0.35, bold: true, color: last ? WHITE : GREY });
        text(s, [{ text: value, options: { fontSize: 46, bold: true } }, { text: unit ? " " + unit : "", options: { fontSize: 18 } }], { x: x + 0.25, y: y + 0.6, w: w - 0.35, h: 0.85, valign: "middle", color: last ? WHITE : INK });
        text(s, how, { x: x + 0.25, y: y + 1.55, w: w - 0.35, h: 0.65, fontSize: 14, color: last ? WHITE : GREY });
        if (i < 3) arrow(s, x + w + 0.08, y + h / 2, x + w + gap - 0.08, y + h / 2, { color: ORANGE, width: 2.5 });
    });
    text(s, "Как се разпределят 2168 ккал", { x: M, y: 5.2, w: 6, h: 0.35, fontSize: 18, bold: true });
    const parts = [["Белтъчини", 180, 4, ORANGE], ["Въглехидрати", 210, 4, BLUE], ["Мазнини", 67.5, 9, GREEN]];
    const total = parts.reduce((sum, [, g, k]) => sum + g * k, 0);
    let x = M;
    parts.forEach(([label, grams, kcal, color], i) => {
        const bw = (W - 2 * M - 0.12) * grams * kcal / total;
        s.addShape(pres.ShapeType.rect, { x, y: 5.7, w: bw, h: 0.5, fill: { color }, objectName: label });
        text(s, [{ text: label + " ", options: { bold: true } }, { text: `${String(grams).replace(".", ",")} г, ${Math.round(grams * kcal / total * 100)} %`, options: { color: GREY } }], { x, y: 6.33, w: bw, h: 0.35 });
        x += bw + 0.06;
    });
}

// --- 9. The forecast -------------------------------------------------------------------------------------------------------------------

const WEIGHTS = [82.40, 82.55, 82.20, 82.10, 82.30, 81.95, 81.90, 82.05, 81.80, 81.75, 81.90, 81.60, 81.50, 81.65, 81.45, 81.35, 81.50, 81.25, 81.15, 81.30,
    81.10, 81.05, 80.95, 81.10, 80.85, 80.80, 80.90, 80.75, 80.70]; // WorkedExampleTests.Weights
{
    const s = content("Линейната регресия прогнозира датата за целта", `Точките са 29 ежедневни измервания. Отделното измерване подвежда, защото теглото се колебае от вода и храна, но линейната регресия намира правата, която минава най-близо до всички точки. Тя показва спад от 0,43 килограма на седмица и достига 78 килограма след 44 дни.

Коефициентът на детерминация е 0,96. Това значи, че правата обяснява 96 % от измененията на теглото. Когато той е нисък, приложението казва, че прогнозата е ориентировъчна.

Долу вдясно е пример за препоръка. Правилото сравнява действителния темп с планирания и винаги показва числата, на които се основава. Правилата са 14.`);
    const n = WEIGHTS.length, mx = (n + 1) / 2, my = WEIGHTS.reduce((a, b) => a + b) / n, goal = 78, last = 73;
    const slope = WEIGHTS.reduce((a, v, i) => a + (i + 1 - mx) * (v - my), 0) / WEIGHTS.reduce((a, _, i) => a + (i + 1 - mx) ** 2, 0);
    const days = Array.from({ length: last }, (_, i) => i + 1), on = day => +(my + slope * (day - mx)).toFixed(3);
    const only = (from, to, value) => days.map(day => day >= from && day <= to ? value(day) : null);
    card(s, M, 1.7, 8.1, 5.0);
    const box = { x: M + 0.15, y: 1.8, w: 7.8, h: 4.8 }, plot = { x: 0.09, y: 0.05, w: 0.87, h: 0.85 };
    s.addChart(pres.ChartType.scatter, [ // finish() gives each series its own line and points
        { name: "Ден", values: days },
        { name: "Измерване", values: only(1, n, day => WEIGHTS[day - 1]) },
        { name: "Регресионна права", values: only(1, n, on) },
        { name: "Прогноза", values: only(n, last, on) },
        { name: "Цел", values: days.map(() => goal) },
    ], {
        ...box, ...AXIS, layout: plot, lineSize: 2.25, lineDataSymbol: "none", chartColors: [GREY, ORANGE, ORANGE, INK],
        valAxisMinVal: 77, valAxisMaxVal: 83, valAxisMajorUnit: 1, valAxisLabelFormatCode: '0" кг"', catAxisMinVal: 1, catAxisMaxVal: last, catAxisMajorUnit: 14,
        valGridLine: { color: THEME.colors.accent6, size: 0.75 }, catGridLine: { style: "none" }, valAxisLineShow: false, showLegend: false,
        objectName: "Графика на теглото", altText: "Измерванията, регресионната права и продължението ѝ до 78 кг на ден 73",
    });
    const at = (day, kg) => [box.x + box.w * (plot.x + plot.w * (day - 1) / (last - 1)), box.y + box.h * (plot.y + plot.h * (83 - kg) / 6)];
    const label = (value, day, kg, w, o) => { const [lx, ly] = at(day, kg); text(s, value, { x: o.align === "right" ? lx - w : lx, y: ly - 0.15, w, h: 0.3, valign: "middle", ...o }); };
    label("29 измервания", 8, 82.65, 2, { color: GREY });
    label("Прогноза", 49, 80.0, 2, { color: ORANGE, bold: true });
    label("Цел: 78 кг", 1.8, 78.28, 2, { bold: true });
    const [ex, ey] = at(last, goal);
    s.addShape(pres.ShapeType.ellipse, { x: ex - 0.1, y: ey - 0.1, w: 0.2, h: 0.2, fill: { color: ORANGE }, line: { color: WHITE, width: 2 }, objectName: "Ден 73" });
    label("ден 73", last - 0.5, 77.6, 1.5, { color: ORANGE, bold: true, align: "right" });
    const x = 9.15, w = W - M - x;
    [["−0,43 кг", "на седмица по правата"], ["R² = 0,96", "правата описва добре данните"], ["44 дни", "остават до 78 кг"]].forEach(([value, label], i) => {
        text(s, value, { x, y: 1.7 + i * 0.98, w, h: 0.55, fontSize: 32, bold: true, color: i === 2 ? ORANGE : INK, valign: "middle" });
        text(s, label, { x, y: 2.25 + i * 0.98, w, h: 0.3, color: GREY });
    });
    card(s, x, 4.8, w, 1.9, { fill: SOFT, flat: true, name: "Препоръка" });
    text(s, "Препоръка по правило", { x: x + 0.25, y: 4.97, w: w - 0.5, h: 0.3, fontSize: 14, bold: true, color: ORANGE });
    text(s, "„Продължавай така.“", { x: x + 0.25, y: 5.27, w: w - 0.5, h: 0.4, fontSize: 20, bold: true, valign: "middle" });
    text(s, "Едно от 14 правила: темпът е −0,53 % на седмица при план −0,5 %.", { x: x + 0.25, y: 5.72, w: w - 0.5, h: 0.85, fontSize: 15 });
}

// --- 10. The menu -----------------------------------------------------------------------------------------------------------------------

{
    const s = content("За менюто по-простият алгоритъм е достатъчно точен", `Менюто е вариант на задачата за раницата: избираме порции така, че калориите и трите макронутриента да са възможно най-близо до целта. Решил съм я по два начина. Алчният алгоритъм добавя на всяка стъпка най-подходящата порция и опитва 40 пъти с различно начало. Динамичното оптимиране пази най-доброто решение за всяко междинно състояние.

Динамичното оптимиране е по-точно, но времето му расте бързо при по-фина стъпка. Алчният алгоритъм се отклонява средно с 0,4 %, тоест с около 9 килокалории на ден. Това няма практическо значение, затова в приложението се използва той.

Ако попитат: резултатите са осреднени за 10 менюта и се възпроизвеждат с командата menu compare.`);
    device(s, "menu", "Примерно дневно меню за 2168 ккал", { x: M + 0.1, y: 1.8, w: 2.25, ratio: PHONE, radius: 0.08 });
    const labels = ["Алчен, 40 опита", "Динамично, стъпка 5 %", "Динамично, стъпка 4 %", "Динамично, стъпка 3 %"];
    const x = 3.75, w = W - M - x;
    card(s, x, 1.73, w, 3.5);
    const bars = (title, values, format, left, width, max, withLabels) => {
        text(s, title, { x: left + (withLabels ? 2.35 : 0.1), y: 1.93, w: width, h: 0.35, bold: true });
        s.addChart(pres.ChartType.bar, [{ name: title, labels, values }], {
            x: left, y: 2.25, w: width, h: 2.85, barDir: "bar", barGapWidthPct: 55, chartColors: [THEME.colors.accent1, "A9A9AF", "A9A9AF", "A9A9AF"], ...AXIS,
            catAxisLabelColor: INK, catAxisLabelFontSize: 14, catAxisOrientation: "maxMin", catAxisHidden: !withLabels, valAxisHidden: true, valAxisMinVal: 0, valAxisMaxVal: max,
            valGridLine: { style: "none" }, catGridLine: { style: "none" }, catAxisLineShow: false, valAxisLineShow: false,
            showValue: true, dataLabelPosition: "outEnd", dataLabelFormatCode: format, dataLabelFontSize: 14, dataLabelFontBold: true, dataLabelFontFace: "+mn-lt", dataLabelColor: INK,
            showLegend: false, objectName: title, altText: title,
        });
    };
    // In tenths of a percent: the literal comma shows on any computer, whatever its decimal separator.
    bars("Отклонение в калориите", [4, 1, 1, 0], '0","0" %"', x + 0.2, 5.15, 5, true);
    bars("Време за едно меню", [45, 60, 190, 920], '0" мс"', x + 5.5, 3.2, 1120, false);
    const half = (w - 0.3) / 2;
    [["Алчен алгоритъм", "Добавя порцията, която най-много доближава менюто до целта. Използва се в приложението."], ["Динамично оптимиране", "Пази най-доброто решение за всяко състояние. Служи за сравнение."]].forEach(([title, body], i) => {
        const left = x + i * (half + 0.3);
        disc(s, left, 5.6, 0.26, i ? GREY : ORANGE);
        text(s, title, { x: left + 0.42, y: 5.53, w: half - 0.42, h: 0.4, fontSize: 18, bold: true, valign: "middle" });
        text(s, body, { x: left + 0.42, y: 5.95, w: half - 0.5, h: 0.75, color: GREY });
    });
}

// --- 11. Every screen -----------------------------------------------------------------------------------------------------------------------

{
    const s = content("Адаптивен интерфейс за телефон, таблет и компютър", `Няма отделна мобилна версия. Същият интерфейс се подрежда в една колона на телефон, в две на таблет, а на компютър менюто минава отляво. Интерфейсът е на български и английски.

Това на компютъра е справката за период. Периодът, видът на тренировката и мускулната група се сменят без презареждане: браузърът заявява само данните във формат JSON и пречертава графиките.

Ако попитат за CSS: писал съм го сам с Grid и Flexbox, с прагове при 768 и 1024 пиксела.`);
    const cw = 6.7, y = 1.8, ch = cw * COMPUTER, base = y + ch;
    device(s, "report-computer", "Справка за период на компютър", { x: M + 0.07, y, w: cw, ratio: COMPUTER, bezel: 0.1, radius: 0.015 });
    const tw = 2.7, px = 11.03, pw = 1.55;
    device(s, "progress-tablet", "Екранът „Прогрес“ на таблет", { x: 7.88, y: base - tw * TABLET, w: tw, ratio: TABLET, bezel: 0.09, radius: 0.03 });
    device(s, "report-weight", "Графика на теглото на телефон", { x: px, y: base - pw * PHONE, w: pw, ratio: PHONE, bezel: 0.06, radius: 0.09 });
    [["Компютър", "от 1024 px: меню отляво", M + 0.07, cw], ["Таблет", "от 768 px: две колони", 7.88, tw], ["Телефон", "една колона", px, pw + 0.1]].forEach(([title, body, x, w]) => {
        text(s, [{ text: title, options: { bold: true, fontSize: 18, breakLine: true } }, { text: body, options: { color: GREY } }], { x, y: base + 0.28, w, h: 0.7, align: "center" });
    });
}

// --- 12. Security ---------------------------------------------------------------------------------------------------------------------------

{
    const s = content("Всяка заплаха има мярка и тест", `Сигурността следва списъка OWASP Top 10. Най-важното е изолацията: филтърът по потребител е на едно място, в контекста на базата, и не се пише наново във всяка заявка. Всички заявки са с параметри, изгледите екранират текста, а формите имат токен против фалшиви заявки.

За всяка мярка има автоматизиран тест. Например един акаунт опитва да отвори запис на друг и трябва да получи отказ.

Ако попитат за паролите: хеширане с PBKDF2 и сол от ASP.NET Core Identity, поне 12 знака, заключване за 15 минути след 5 грешни опита.`);
    const gap = 0.3, w = (W - 2 * M - 2 * gap) / 3, h = 2.35;
    [
        ["Достъп до чужди данни", "Глобален филтър по потребител в EF Core и проверка на ролята"],
        ["SQL инжекция", "Само параметризирани заявки, без сглобяване на SQL от текст"],
        ["XSS", "Razor екранира текста, а CSP забранява вградени скриптове"],
        ["CSRF", "Токен при всяка промяна и бисквитки със SameSite=Lax"],
        ["Налучкване на парола", "Заключване за 15 мин след 5 грешни опита, лимит на заявките и хеш PBKDF2"],
        ["Административен достъп", "Роля и ключ за достъп (passkey), а всяко действие се записва в журнал"],
    ].forEach(([threat, measure], i) => {
        const x = M + (i % 3) * (w + gap), y = 1.7 + Math.floor(i / 3) * (h + gap);
        card(s, x, y, w, h, { name: threat });
        disc(s, x + 0.3, y + 0.33, 0.3);
        text(s, threat, { x: x + 0.7, y: y + 0.28, w: w - 0.75, h: 0.4, fontSize: 18, bold: true, valign: "middle" });
        text(s, measure, { x: x + 0.3, y: y + 0.92, w: w - 0.6, h: 1.2, fontSize: 18, color: GREY });
    });
}

// --- 13. Tests --------------------------------------------------------------------------------------------------------------------------------

{
    const s = content("Формулите са проверени с независими изчисления", `Тестовете са на четири нива и се изпълняват автоматично при всяка промяна. Изчисленията се проверяват спрямо стойности, пресметнати предварително по формулите, без кода на приложението. Вдясно са пет от тях за демонстрационния профил и всички съвпадат.

Интеграционните тестове работят с истинска база PostgreSQL, а не с имитация. Браузърните минават през екраните в Chromium и WebKit. Отделно в записката има 16 функционални сценария.`);
    text(s, [{ text: "2950+", options: { fontSize: 66, bold: true, color: ORANGE, breakLine: true } }, { text: "автоматизирани теста при всяка промяна", options: { fontSize: 18, color: GREY } }], { x: M, y: 1.6, w: 5.6, h: 1.5 });
    s.addChart(pres.ChartType.bar, [{ name: "Тестове", labels: ["Изчисления", "С истинска база", "В браузър", "Клиентски скриптове"], values: [1081, 1523, 188, 166] }], {
        x: M - 0.1, y: 3.3, w: 5.8, h: 3.4, barDir: "bar", barGapWidthPct: 45, chartColors: [ORANGE], ...AXIS, catAxisLabelColor: INK, catAxisLabelFontSize: 15, catAxisOrientation: "maxMin",
        valAxisHidden: true, valAxisMinVal: 0, valAxisMaxVal: 1800, valGridLine: { style: "none" }, catGridLine: { style: "none" }, catAxisLineShow: false, valAxisLineShow: false,
        showValue: true, dataLabelPosition: "outEnd", dataLabelFormatCode: "0", dataLabelFontSize: 15, dataLabelFontBold: true, dataLabelFontFace: "+mn-lt", dataLabelColor: INK, showLegend: false,
        objectName: "Тестове по вид", altText: "1081 теста на изчисленията, 1523 с истинска база, 188 в браузър и 166 на клиентските скриптове",
    });
    const x = 6.75, w = W - M - x, head = (v, align) => ({ text: v, options: { bold: true, color: GREY, fontSize: 14, align } });
    card(s, x, 1.7, w, 5.0);
    const rows = [["ИТМ (BMI)", "24,9"], ["Базов метаболизъм", "1832 ккал"], ["Дневна нужда", "2615 ккал"], ["Калории за целта", "2168 ккал"], ["Остават до 78 кг", "44 дни"]];
    s.addTable([[head("Показател", "left"), head("Очаквано", "right"), head("Приложение", "right")],
        ...rows.map(([label, value]) => [{ text: label, options: { align: "left" } }, { text: value, options: { align: "right" } }, { text: value, options: { align: "right", bold: true, color: ORANGE } }])], {
        x: x + 0.25, y: 1.85, w: w - 0.5, colW: [2.783, 1.25, 1.35], rowH: [0.6, 0.8, 0.8, 0.8, 0.8, 0.8], fontSize: 17, color: INK, valign: "middle", border: { type: "none" }, objectName: "Очаквано и получено",
    });
}

// --- 14. Conclusion -----------------------------------------------------------------------------------------------------------------------------

{
    const s = pres.addSlide({ masterName: "Тъмен с тясно заглавие" });
    s.addText("Целта е постигната и тезата е потвърдена", { placeholder: "title" });
    const step = (W - 2 * M + 0.5) / 3, w = step - 0.5;
    [
        ["Тезата", ["Регресията описва теглото с R² = 0,96", "Калориите в менюто са на 0,4 % от целта", "Анализът работи без интернет"]],
        ["Приносите", ["Тренировки, хранене и анализ на едно място", "Дневна нужда, адаптирана по данните", "Сравнение на два алгоритъма за меню"]],
        ["Развитието", ["Плодове и зеленчуци, натрий и свободни захари", "Белтъчини според часа на тренировката", "Споделяне на храни с Open Food Facts"]],
    ].forEach(([title, lines], i) => {
        const x = M + i * step;
        text(s, title, { x, y: 1.85, w, h: 0.5, fontSize: 24, bold: true, color: BRIGHT });
        lines.forEach((line, k) => {
            const y = 2.55 + k * 0.92;
            disc(s, x, y + 0.05, 0.22, BRIGHT);
            text(s, line, { x: x + 0.38, y, w: w - 0.38, h: 0.7, fontSize: 18, color: WHITE });
        });
    });
    s.addImage({ path: path.join(__dirname, "plate-dark.png"), x: M, y: 5.72, w: 1.05, h: 1.05, altText: "Знакът на Plate", objectName: "Знак" });
    text(s, [{ text: "Благодаря за вниманието!", options: { fontSize: 28, bold: true, breakLine: true } }, { text: "Следва демонстрация на приложението.", options: { fontSize: 18, color: LINE } }], { x: M + 1.35, y: 5.72, w: 9, h: 1.05, color: WHITE, valign: "middle" });
    s.addNotes(`Осемте задачи са изпълнени. Тезата се потвърди: с прозрачни математически методи върху обединени данни се получават адаптивна оценка, прогноза и меню без външна услуга.

Проектът може да се развие в три посоки: още показатели за храненето, разпределение на белтъчините според тренировките и споделяне на проверени храни с Open Food Facts.

Благодаря за вниманието! Сега ще ви покажа приложението, а после с удоволствие ще отговоря на въпросите ви.`);
}

// --- What the library can't write --------------------------------------------------------------------------------------------------------------

async function finish(file) {
    const zip = await JSZip.loadAsync(fs.readFileSync(file));
    const edit = async (pattern, change) => {
        for (const name of Object.keys(zip.files).filter(n => pattern.test(n)))
            zip.file(name, change(await zip.file(name).async("string"), name));
    };
    const scheme = Object.entries(THEME.colors).map(([k, v]) => `<a:${k}><a:srgbClr val="${v}"/></a:${k}>`).join("");
    await edit(/^ppt\/theme\/theme\d+\.xml$/, xml => xml.replace(/<a:clrScheme[\s\S]*?<\/a:clrScheme>/, `<a:clrScheme name="${THEME.name}">${scheme}</a:clrScheme>`).replace(/(<a:theme [^>]*name=")[^"]*/, `$1${THEME.name}`));
    // Rounded screens, a soft fade between slides, and Bulgarian as the proofing language.
    const round = (xml, tag, name) => xml.replace(new RegExp(`<p:${tag}>(?:(?!</p:${tag}>)[\\s\\S])*?name="${name}( горе)?\\|(\\d+)"[\\s\\S]*?</p:${tag}>`, "g"), (all, top, r) => all
        .replace(/<a:prstGeom[\s\S]*?<\/a:prstGeom>/, top
            ? `<a:prstGeom prst="round2SameRect"><a:avLst><a:gd name="adj1" fmla="val ${r}"/><a:gd name="adj2" fmla="val 0"/></a:avLst></a:prstGeom>`
            : `<a:prstGeom prst="roundRect"><a:avLst><a:gd name="adj" fmla="val ${r}"/></a:avLst></a:prstGeom>`)
        .replace(`name="${name}${top ?? ""}|${r}"`, `name="${name}"`));
    await edit(/^ppt\/slides\/slide\d+\.xml$/, xml => round(round(xml, "pic", "Екран"), "sp", "Рамка")
        .replace("</p:clrMapOvr>", '</p:clrMapOvr><p:transition spd="med"><p:fade/></p:transition>'));
    await edit(/^ppt\/(slides|notesSlides|slideLayouts|slideMasters)\/[^/]+\.xml$/, xml => xml.replace(/lang="en-US"/g, 'lang="bg-BG"')
        .replace(/<a:t>[^<]*<\/a:t>/g, t => t // A number stays on the line of its unit.
            .replace(/(\d) (?=(?:%|ккал|кг|г|см|мин|мс|дни|px|грешни|опита|знака|теста|повторения)(?![а-я]))/g, "$1\u00a0").replace(/ = (?=\d)/g, "\u00a0=\u00a0").replace(/\bт\. (?=\d)/g, "т.\u00a0")));
    // An empty value isn't valid in a chart: the point has to be missing. In the forecast, the weigh-ins are points without
    // a line and the part of the line after today is dashed.
    const pen = { "Измерване": "<a:ln><a:noFill/></a:ln>", "Прогноза": '<a:prstDash val="sysDash"/>' };
    await edit(/^ppt\/charts\/chart\d+\.xml$/, xml => xml.replace(/<c:pt idx="\d+"><c:v><\/c:v><\/c:pt>/g, "").replace(/<c:ser>[\s\S]*?<\/c:ser>/g, ser => {
        if (ser.includes("<c:v>Измерване</c:v>"))
            return ser.replace(/<a:ln [\s\S]*?<\/a:ln>/, pen["Измерване"]).replace(/<c:marker>[\s\S]*?<\/c:marker>/,
                '<c:marker><c:symbol val="circle"/><c:size val="7"/><c:spPr><a:solidFill><a:schemeClr val="tx2"/></a:solidFill><a:ln><a:noFill/></a:ln></c:spPr></c:marker>');
        return ser.includes("<c:v>Прогноза</c:v>") ? ser.replace(/<a:prstDash val="solid"\/>/, pen["Прогноза"]) : ser;
    })
        // Both axes of a scatter chart get the format of the vertical one.
        .replace(/(<c:axPos val="b"\/>(?:(?!<\/c:valAx>)[\s\S])*?formatCode=")0&quot; кг&quot;/, "$1&quot;ден &quot;0"));
    // Without the folder entries the library adds, which some online viewers refuse.
    const clean = new JSZip();
    for (const entry of Object.values(zip.files).filter(f => !f.dir))
        clean.file(entry.name, await entry.async("nodebuffer"), { createFolders: false });
    fs.writeFileSync(file, await clean.generateAsync({ type: "nodebuffer", compression: "DEFLATE" }));
}

(async () => {
    const out = path.join(root, "dist");
    fs.mkdirSync(out, { recursive: true });
    const file = path.join(out, `${person.outputName}_Presentation.pptx`);
    await pres.writeFile({ fileName: file });
    await finish(file);
    console.log(file);
})();
