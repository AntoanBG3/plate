'use strict';

// This static example has its own tiny catalogue and no backend. Only numbers enter the sample log.
const main = document.querySelector('main');
const root = document.documentElement;
const t = (en, bg) => root.lang === 'bg' ? bg : en;
const icon = name => `<svg class="icon" aria-hidden="true"><use href="#i-${name}"/></svg>`;
const num = value => Math.round(value * 10) / 10;
const exercises = [
    { name: () => t('Bench press', 'Лежанка'), kg: 65, reps: 8 },
    { name: () => t('Barbell row', 'Гребане с щанга'), kg: 55, reps: 10 },
];
const foods = [
    { name: () => t('Oats, yogurt and berries', 'Овес, кисело мляко и горски плодове'), kcal: 462, protein: 28 },
    { name: () => t('Chicken and rice', 'Пиле с ориз'), kcal: 648, protein: 51 },
    { name: () => t('Salmon and potatoes', 'Сьомга с картофи'), kcal: 540, protein: 42 },
    { name: () => t('Greek yogurt', 'Цедено кисело мляко'), kcal: 148, protein: 20 },
    { name: () => t('Banana', 'Банан'), kcal: 105, protein: 1 },
];
const trend = [78.9, 78.8, 78.8, 78.6, 78.5, 78.6, 78.5, 78.3, 78.4, 78.2, 78.2, 78.1, 78, 77.9];
const meals = [{ food: 0, portions: 1 }, { food: 1, portions: 1 }];
const sets = exercises.flatMap(({ kg, reps }, exercise) =>
    [1, 2, 3].map(n => ({ exercise, n, kg, reps, done: false })));
const count = () => sets.filter(s => s.done).length;
const next = () => sets.find(s => !s.done);
const volume = () => num(sets.reduce((sum, s) => sum + (s.done ? s.kg * s.reps : 0), 0));
const unit = () => t('g', 'г');
const kg = () => t('kg', 'кг');
const calories = () => t('kcal', 'ккал');
const total = field => Math.round(meals.reduce((sum, m) => sum + foods[m.food][field] * m.portions, 0));
let screen = 'today';
let restUntil = 0;
let period = 14;
let food = 2;
let portions = 1;
let justAdded = false;

function gauge(kind, used, goal, label) {
    const arc = 'M31.16 118.84 A62 62 0 1 1 118.84 118.84';
    const protein = kind === 'protein';
    return `<div class="gauge ${used > goal ? 'over' : ''}">
        <svg viewBox="0 0 150 128" aria-hidden="true">
            <path class="track" d="${arc}"/>
            <path class="bar-${kind}" d="${arc}" pathLength="100" stroke-dasharray="${Math.min(100, 100 * used / goal)} 100"/>
        </svg>
        <div class="gauge-center">
            <div class="gauge-value num">${protein ? Math.max(0, goal - used) + ' <small>' + unit() + '</small>' : Math.abs(goal - used)}</div>
            <div class="gauge-label">${label}</div>
        </div></div>`;
}

function nutrition() {
    const kcal = total('kcal');
    const protein = total('protein');
    return `<div class="gauges">
        ${gauge('kcal', kcal, 2200, kcal > 2200 ? t('kcal over', 'ккал над целта') : t('kcal left', 'ккал остават'))}
        ${gauge('protein', protein, 140, t('protein left', 'протеин до целта'))}
        </div><p class="gauges-foot footnote num">${kcal} / 2200 ${calories()} · ${protein} / 140 ${unit()} ${t('protein', 'протеин')}</p>`;
}

function chart(days) {
    const values = trend.slice(-days);
    const y = value => 10 + (values[0] - value) * 70;
    const points = values.map((value, i) => `${i * 286 / (days - 1)},${y(value)}`);
    return `<div class="line"><strong class="title num">${trend.at(-1)} ${kg()}</strong>
        <span class="subhead num">${num(trend.at(-1) - values[0])} ${kg()}</span></div>
        <svg class="demo-chart" viewBox="-2 0 290 92" aria-hidden="true">
            ${[10, 45, 80].map(y => `<line x2="286" y1="${y}" y2="${y}"/>`).join('')}
            <polyline points="${points.join(' ')}"/><circle cx="286" cy="${y(values.at(-1))}" r="3" fill="currentColor"/>
        </svg><div class="line footnote"><span>${days} ${t('days', 'дни')}</span><span>${t('Today', 'Днес')}</span></div>`;
}

function section(title, content) {
    return `<section><h2 class="section-title">${title}</h2>${content}</section>`;
}

function today() {
    const action = !next() ? t('View workout', 'Виж тренировката') : count() ? t('Resume workout', 'Продължи тренировката') : t('Start workout', 'Започни тренировка');
    return `<div class="demo-grid">
        ${section(t('Food today', 'Храна днес'), `<button class="card tap" data-go="food">${nutrition()}</button>
            <button class="btn btn-block btn-tinted padded" data-go="food">${icon('plus')} ${t('Log food', 'Добави храна')}</button>`)}
        ${section(t('Workout', 'Тренировка'), `<div class="card card-pad">
            <p class="footnote">${!next() ? t('Done today', 'Завършена днес') : count() ? t('In progress', 'В ход') : t('Up next', 'Следва')}</p>
            <h3 class="title">${t('Upper body', 'Горна част')}</h3>
            <p class="subhead">${exercises.map(e => e.name()).join(' · ')}</p>
            <p class="footnote padded">${count()} / ${sets.length} ${t('sets', 'серии')} · ${volume()} ${kg()}</p>
            <button class="btn btn-primary btn-block padded" data-go="train">${icon(next() ? 'play' : 'done')} ${action}</button></div>`)}
        ${section(t('Trend weight', 'Тенденция в теглото'), `<button class="card card-pad tap" data-go="progress">${chart(14)}</button>`)}
        ${meals.length ? section(t('Recent meals', 'Последни хранения'), `<div class="list">${meals.slice(-3).reverse().map(m => `
            <button class="row row-link" data-go="food"><span class="row-main">${foods[m.food].name()}
                <span class="row-sub">${macros(m.food, m.portions)}</span></span>${icon('chevron')}</button>`).join('')}</div>`) : ''}
    </div>`;
}

function setRow(s, i) {
    const exercise = exercises[s.exercise];
    const label = `${exercise.name()} · ${t('Set', 'Серия')} ${s.n}`;
    const field = (key, name, max, step) => `<label class="set-field">
        <input aria-label="${label} · ${name}" data-set="${i}" data-field="${key}" type="number" inputmode="${step === 1 ? 'numeric' : 'decimal'}"
            required min="${step}" max="${max}" step="${step}" value="${s[key]}" ${s.done ? 'readonly' : ''}></label>`;
    return `<div class="set-row ${s.done ? 'done' : s === next() ? 'is-next' : ''}"><div class="set-content">
        <span class="set-n">${s.n}</span><span class="set-last">${exercise.kg} × ${exercise.reps}</span>
        ${field('kg', kg(), 999, 0.1)}${field('reps', t('Reps', 'Повторения'), 99, 1)}
        <button class="done-btn" data-toggle="${i}" aria-pressed="${s.done}" aria-label="${label}">
            <span class="disc"><svg viewBox="0 0 24 24" aria-hidden="true"><path class="check" pathLength="1" d="M5 12l5 5 9-10"/></svg></span>
        </button></div></div>`;
}

function train() {
    const upcoming = next();
    const status = upcoming ? t('Tap a circle to log a set.', 'Докосни кръгче, за да запишеш серия.') : t('Workout complete', 'Тренировката е завършена');
    return `<div class="card card-pad demo-rest line">
        <div><strong id="clock" class="num" role="timer"></strong>
        <p class="subhead" id="hint">${status}</p>
        <p class="footnote">${count()} / ${sets.length} ${t('sets', 'серии')} · ${volume()} ${kg()}</p></div>
        <button class="btn btn-small btn-secondary" id="skip" hidden>${t('Skip', 'Пропусни')}</button>
        ${upcoming ? '' : `<button class="btn btn-small btn-primary" data-go="today">${t('Done', 'Готово')}</button>`}</div>
        <div class="demo-grid">${exercises.map((exercise, index) => `<section class="ex-card">
            <div class="ex-head"><h2 class="ex-name">${exercise.name()}</h2></div>
            <div class="set-head"><span>№</span><span class="set-last-head">${t('Last', 'Преди')}</span><span>${kg()}</span><span>${t('Reps', 'Повт.')}</span></div>
            ${sets.map((s, i) => s.exercise === index ? setRow(s, i) : '').join('')}
        </section>`).join('')}</div>`;
}

function tick() {
    if (screen !== 'train' || !next()) return;
    const left = Math.ceil((restUntil - Date.now()) / 1000);
    const timer = document.querySelector('#clock');
    const s = next();
    timer.textContent = left > 0 ? `${t('Rest', 'Почивка')} · ${Math.floor(left / 60)}:${String(left % 60).padStart(2, '0')}` : '';
    document.querySelector('#skip').hidden = left <= 0;
    if (count()) document.querySelector('#hint').textContent = `${t('Next', 'Следва')} · ${exercises[s.exercise].name()} · ${s.n}/3`;
}

function macros(index, amount) {
    return `${Math.round(foods[index].kcal * amount)} ${calories()} · ${num(foods[index].protein * amount)} ${unit()} ${t('protein', 'протеин')}`;
}

function diary() {
    return `<div class="demo-grid">
        ${section(t('Saved meals', 'Запазени хранения'), `<div class="card card-pad">
            <label class="meal-choice">${t('Meal', 'Хранене')}<select id="meal">${foods.map((f, i) => `<option value="${i}" ${i === food ? 'selected' : ''}>${f.name()}</option>`).join('')}</select></label>
            <label class="line padded">${t('Servings', 'Порции')}<input class="number" id="portions" type="number" required min="0.25" max="4" step="0.25" value="${portions}"></label>
            <p class="subhead padded" id="preview" aria-live="polite">${macros(food, portions)}</p>
            <button class="btn btn-primary btn-block padded" id="add">${icon('plus')} ${t('Log meal', 'Запиши храненето')}</button>
            ${justAdded ? `<p class="footnote padded" role="status">${t('Logged', 'Записано')} · ${foods[meals.at(-1).food].name()} · ${macros(meals.at(-1).food, meals.at(-1).portions)}</p>` : ''}</div>`)}
        ${section(t('Food today', 'Храна днес'), `<div class="card">${nutrition()}</div>
            <div class="list padded">${meals.map((m, i) => `<div class="row"><span class="row-main">${m.portions} × ${foods[m.food].name()}
                <span class="row-sub">${macros(m.food, m.portions)}</span></span>
                <button class="icon-btn" data-remove="${i}" aria-label="${t('Remove', 'Премахни')} ${foods[m.food].name()}">${icon('trash')}</button></div>`).join('')}</div>`)}
    </div>`;
}

function progress() {
    return `<div class="demo-grid">
        ${section(t('Trend weight', 'Тенденция в теглото'), `<div class="card card-pad">${chart(period)}
            <div class="btn-row padded">${[7, 14].map(days => `<button class="btn btn-small ${period === days ? 'btn-tinted' : 'btn-secondary'}"
            data-days="${days}" aria-pressed="${period === days}">${days} ${t('days', 'дни')}</button>`).join('')}</div></div>`)}
        ${section(t('Training volume', 'Тренировъчен обем'), `<div class="card card-pad">
            <p class="footnote">${t('Today', 'Днес')}</p><p class="title num">${volume()} ${kg()}</p>
            ${exercises.map((e, i) => `<p class="line volume"><span>${e.name()}</span>
                <strong>${sets.filter(s => s.done && s.exercise === i).length} / 3</strong></p>`).join('')}
            <button class="btn btn-block btn-tinted padded" data-go="train">${t('Workout', 'Тренировка')}</button></div>`)}
    </div>`;
}

function settings() {
    return `<div class="demo-grid">
        ${section(t('Appearance', 'Изглед'), `<div class="list">
            <button class="row row-link" id="theme"><span class="row-main">${t('Theme', 'Тема')}</span>${root.dataset.theme === 'dark' ? t('Dark', 'Тъмна') : t('Light', 'Светла')} ${icon('chevron')}</button>
            <button class="row row-link" id="language"><span class="row-main">${t('Language', 'Език')}</span>${t('English', 'Български')} ${icon('chevron')}</button></div>`)}
        ${section(t('About this demo', 'За демото'), `<div class="card card-pad">
            <p>${t('Try a sample workout and meal log. Changes stay in this tab and disappear on reload. Install Plate for the full app.', 'Изпробвай примерна тренировка и хранителен дневник. Промените остават в този раздел и изчезват при презареждане. Инсталирай Plate за всички функции.')}</p>
            <a class="btn btn-tinted btn-block padded" href="https://github.com/AntoanBG3/plate#quickstart">${t('Self-host Plate', 'Инсталирай Plate')}</a></div>`)}
    </div>`;
}

function render() {
    const pages = {
        today: [t('Today', 'Днес'), today],
        train: [t('Train', 'Тренировки'), train],
        food: [t('Food', 'Храна'), diary],
        progress: [t('Progress', 'Напредък'), progress],
        settings: [t('Settings', 'Настройки'), settings],
    };
    document.querySelector('#banner').innerHTML = `<div class="line"><img src="icon-192.png" width="36" height="36" alt="">
        <div><strong>Plate · ${t('Demo', 'Демо')}</strong><p class="caption">${t('Sample data · resets on reload', 'Примерни данни до презареждане')}</p></div></div>
        <button id="reset">${t('Reset', 'Нулирай')}</button>`;
    document.querySelector('nav').innerHTML = Object.entries(pages).map(([id, [label]]) =>
        `<button data-go="${id}" class="tab ${id === screen ? 'is-active' : ''}" ${id === screen ? 'aria-current="page"' : ''}>
            ${icon(id)}<span class="tab-label">${label}</span></button>`).join('');
    const [label, view] = pages[screen];
    document.title = `${label} · Plate ${t('demo', 'демо')}`;
    main.innerHTML = `<header class="page-head"><h1 class="large-title">${screen === 'train' ? t('Upper body', 'Горна част') : label}</h1></header>${view()}`;
    tick();
}

main.addEventListener('input', ({ target }) => {
    if (target.dataset.field) {
        if (target.validity.valid) sets[target.dataset.set][target.dataset.field] = target.valueAsNumber;
    } else if (target.id === 'meal' || target.id === 'portions') {
        food = Number(document.querySelector('#meal').value);
        document.querySelector('[role=status]')?.remove();
        const input = document.querySelector('#portions');
        if (input.validity.valid) portions = input.valueAsNumber;
        document.querySelector('#preview').textContent = input.validity.valid ? macros(food, portions) : t('Choose 0.25 to 4 servings in quarter steps.', 'Избери от 0.25 до 4 порции със стъпка 0.25.');
        document.querySelector('#add').disabled = !input.validity.valid;
    }
});

document.addEventListener('click', event => {
    const button = event.target.closest('button');
    if (!button) return;
    const { go, toggle, remove, days } = button.dataset;
    justAdded = button.id === 'add';
    if (go) screen = go;
    else if (button.id === 'reset') return location.reload();
    else if (button.id === 'skip') restUntil = 0;
    else if (button.id === 'language') root.lang = t('bg', 'en');
    else if (button.id === 'theme') root.dataset.theme = root.dataset.theme === 'dark' ? 'light' : 'dark';
    else if (button.id === 'add') {
        meals.push({ food, portions });
        portions = 1;
    } else if (remove !== undefined) meals.splice(Number(remove), 1);
    else if (days) period = Number(days);
    else if (toggle !== undefined) {
        const invalid = main.querySelector('input:invalid');
        if (invalid) return invalid.reportValidity();
        const s = sets[toggle];
        s.done = !s.done;
        restUntil = s.done && next() ? Date.now() + 90000 : 0;
    }
    render();
    if (go) {
        window.scrollTo(0, 0);
        main.focus({ preventScroll: true });
    } else if (button.id) document.getElementById(button.id)?.focus({ preventScroll: true });
    else if (toggle !== undefined) main.querySelectorAll('.done-btn')[toggle].focus({ preventScroll: true });
});

render();
setInterval(tick, 1000);
