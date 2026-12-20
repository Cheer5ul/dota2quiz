// Dota 2 quiz Mini App. Plain JS, no build step. All text goes in via textContent (never innerHTML with data).
const tg = window.Telegram?.WebApp;
tg?.ready();
tg?.expand();
tg?.setHeaderColor?.('#0b0f17');
tg?.setBackgroundColor?.('#0b0f17');
const initData = tg?.initData || '';

const $ = id => document.getElementById(id);
const el = (tag, cls, text) => {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  if (text !== undefined) e.textContent = text;
  return e;
};
const haptic = kind => tg?.HapticFeedback?.notificationOccurred?.(kind);

const DIFF = { Easy: 'ЛЁГКИЙ', Medium: 'СРЕДНИЙ', Hard: 'СЛОЖНЫЙ' };
const LEVELS = [[20, 'Нубик', '🐣'], [40, 'Новичок', '🙂'], [60, 'Средний', '⚔️'], [80, 'Про', '🔥'], [101, 'Гений', '🧠']];
const LONG_OPTION = 26;

let quiz = null, i = 0, score = 0, history = [], hintUsed = false, answered = false, lastGiven = '';

function show(id) {
  document.querySelectorAll('.screen').forEach(s => s.classList.toggle('active', s.id === id));
  window.scrollTo(0, 0);
}
function loading(on) { $('loading').classList.toggle('hidden', !on); }

// ---------- home ----------

function renderHistory() {
  const list = JSON.parse(localStorage.getItem('dq-history') || '[]');
  $('historyBox').classList.toggle('hidden', list.length === 0);
  const ol = $('historyList');
  ol.replaceChildren(...list.slice(0, 8).map(h => {
    const li = el('li');
    li.append(el('span', '', `${h.date} · ${h.emoji} ${h.level}`), el('b', '', `${h.score}/${h.max}`));
    return li;
  }));
}

async function startQuiz() {
  loading(true);
  try {
    const res = await fetch('/api/quiz');
    if (!res.ok) throw new Error(res.status);
    quiz = await res.json();
  } catch (e) {
    loading(false);
    tg?.showAlert ? tg.showAlert('Не удалось загрузить вопросы. Попробуй ещё раз.') : alert('Не удалось загрузить вопросы.');
    return;
  }
  // Preload pictures so questions open instantly.
  quiz.questions.forEach(q => [...(q.images || []), q.map?.url].filter(Boolean).forEach(src => { new Image().src = src; }));
  $('patch').textContent = `патч ${quiz.patch}`;
  i = 0; score = 0; history = [];
  loading(false);
  show('game');
  renderQuestion();
}

// ---------- game ----------

function progress(container, current) {
  container.replaceChildren(...quiz.questions.map((_, n) =>
    el('i', n < history.length ? (history[n] ? 'ok' : 'bad') : n === current ? 'now' : '')));
}

function picture(src, label, cls) {
  const box = el('div', 'pic ' + (cls || ''));
  const img = el('img');
  img.src = src;
  img.alt = label || '';
  img.decoding = 'async';
  box.append(img);
  if (label) box.append(el('div', 'label', label));
  return { box, img };
}

function renderVisual(q) {
  const v = $('visual');
  v.replaceChildren();
  const imgs = q.images || [], labels = q.labels || [];
  if (q.kind === 'Single') {
    const { box, img } = picture(imgs[0], labels[0], 'single');
    // Hero portraits and ability icons are larger at the source; let them be wider.
    img.onload = () => { if (img.naturalWidth >= 380) img.classList.add('wide'); };
    v.append(box);
  } else if (q.kind === 'Versus') {
    const wrap = el('div', 'versus');
    wrap.append(picture(imgs[0], labels[0]).box, el('div', 'vs', 'VS'), picture(imgs[1], labels[1]).box);
    v.append(wrap);
  } else if (q.kind === 'Grid') {
    const wrap = el('div', 'grid' + (imgs.length <= 2 || imgs.length === 4 ? ' two' : ''));
    imgs.forEach((src, n) => wrap.append(picture(src, labels[n]).box));
    v.append(wrap);
  } else if (q.kind === 'Quote') {
    const box = el('div', 'quote');
    box.append(el('small', '', 'ОПИСАНИЕ СПОСОБНОСТИ'), document.createTextNode(q.quote));
    v.append(box);
  } else if (q.kind === 'Map') {
    const box = el('div', 'map');
    const img = el('img');
    img.src = q.map.url;
    img.alt = 'Карта';
    const legend = el('div', 'legend');
    [['Ты', 'var(--green)'], ['Союзники', 'var(--blue)'], ['Враги', 'var(--red)']].concat(q.map.wards ? [['Вард', 'var(--yellow)']] : [])
      .forEach(([t, c]) => { const s = el('span', '', t); s.style.setProperty('--c', c); legend.append(s); });
    if (q.map.missing > 0) legend.append(el('span', 'missing', `Не видно: ${q.map.missing}`));
    box.append(img, legend);
    v.append(box);
  }
}

function renderQuestion() {
  const q = quiz.questions[i];
  hintUsed = false;
  answered = false;
  $('counter').textContent = `${i + 1} / ${quiz.questions.length}`;
  const chip = $('chip');
  chip.textContent = DIFF[q.difficulty];
  chip.className = 'chip ' + q.difficulty;
  progress($('progress'), i);
  $('category').textContent = `${q.category} · ${q.points} очков`;
  renderVisual(q);
  $('question').textContent = q.text;
  $('feedback').classList.add('hidden');
  $('hintText').classList.add('hidden');

  const isNumber = q.type === 'Number';
  $('numberBox').classList.toggle('hidden', !isNumber);
  $('numberInput').value = '';
  $('hintBtn').classList.toggle('hidden', !(isNumber || q.hint));
  $('hintBtn').textContent = isNumber ? '🤔 Не знаю — покажи варианты (½ очков)' : '💡 Подсказка (½ очков)';
  renderOptions(q, !isNumber);
  window.scrollTo(0, 0);
}

function renderOptions(q, visible) {
  const box = $('options');
  box.replaceChildren();
  if (!visible) return;
  const short = q.options.every(o => o.length <= 12) && q.options.length <= 4;
  box.className = 'options' + (short ? ' two' : '');
  q.options.forEach((text, n) => {
    const b = el('button', 'opt');
    // Map options already start with "A — ".
    if (/^[A-D] — /.test(text)) { b.append(el('b', '', text[0]), document.createTextNode(text.slice(4))); }
    else b.textContent = text;
    b.onclick = () => answer(n, text);
    box.append(b);
  });
}

function useHint() {
  const q = quiz.questions[i];
  if (answered || hintUsed) return;
  hintUsed = true;
  $('hintBtn').classList.add('hidden');
  if (q.type === 'Number') renderOptions(q, true);
  else if (q.hint) { $('hintText').textContent = '💡 ' + q.hint; $('hintText').classList.remove('hidden'); }
}

function answer(index, givenText) {
  if (answered) return;
  const q = quiz.questions[i];
  const correct = index === q.correct;
  finishAnswer(q, correct, givenText);
  document.querySelectorAll('#options .opt').forEach((b, n) => {
    b.disabled = true;
    if (n === q.correct) b.classList.add('right');
    else if (n === index) b.classList.add('wrong');
  });
}

function answerNumber() {
  if (answered) return;
  const q = quiz.questions[i];
  const raw = $('numberInput').value.replace(/\s/g, '');
  if (!/^\d+$/.test(raw)) { $('numberInput').focus(); return; }
  $('numberInput').blur();
  finishAnswer(q, Number(raw) === q.correctNumber, raw);
}

function finishAnswer(q, correct, given) {
  answered = true;
  const points = correct ? (hintUsed ? Math.floor(q.points / 2) : q.points) : 0;
  score += points;
  history.push(correct);
  haptic(correct ? 'success' : 'error');
  progress($('progress'), i + 1 < quiz.questions.length ? i + 1 : -1);
  $('hintBtn').classList.add('hidden');
  $('numberBox').classList.add('hidden');

  const correctText = q.type === 'Number' ? String(q.correctNumber) : q.options[q.correct];
  const verdict = $('verdict');
  verdict.className = 'verdict ' + (correct ? 'ok' : 'bad');
  verdict.textContent = correct ? `✅ Верно! +${points}` : `❌ Неверно. Правильно: ${correctText}`;
  $('why').textContent = q.explanation || '';
  $('nextBtn').textContent = i + 1 < quiz.questions.length ? 'Дальше' : 'Результат';
  $('reportBtn').classList.remove('hidden');
  $('reportBox').classList.add('hidden');
  $('reportDone').classList.add('hidden');
  $('reportText').value = '';
  lastGiven = String(given);
  $('feedback').classList.remove('hidden');
  $('feedback').scrollIntoView({ behavior: 'smooth', block: 'nearest' });

  post('/api/answer', {
    initData, id: q.id, text: q.text, difficulty: q.difficulty, category: q.category,
    given: String(given), correctAnswer: correctText, correct, hint: hintUsed,
  });
}

function next() {
  i++;
  if (i < quiz.questions.length) renderQuestion();
  else finish();
}

// "🚩 Ошибка в вопросе": goes to the admin chat and logs/reports-*.jsonl.
function openReport() {
  $('reportBtn').classList.add('hidden');
  $('reportBox').classList.remove('hidden');
  $('reportText').focus();
}

async function sendReport() {
  const q = quiz.questions[i];
  const correctAnswer = q.type === 'Number' ? String(q.correctNumber) : q.options[q.correct];
  $('reportSend').disabled = true;
  await post('/api/report', { initData, id: q.id, text: q.text, correctAnswer, given: lastGiven, comment: $('reportText').value.trim() });
  $('reportSend').disabled = false;
  $('reportBox').classList.add('hidden');
  $('reportDone').classList.remove('hidden');
  haptic('success');
}

// ---------- result ----------

async function finish() {
  const max = quiz.questions.reduce((s, q) => s + q.points, 0);
  const percent = max ? Math.floor(score * 100 / max) : 0;
  const [, level, emoji] = LEVELS.find(([limit]) => percent < limit);
  const correctCount = history.filter(Boolean).length;
  const color = percent < 40 ? 'var(--red)' : percent < 60 ? 'var(--yellow)' : percent < 80 ? 'var(--blue)' : 'var(--green)';

  show('result');
  $('percent').textContent = percent + '%';
  $('level').textContent = `${emoji} ${level}`;
  $('level').style.color = color;
  $('statCorrect').textContent = `${correctCount}/${quiz.questions.length}`;
  $('statScore').textContent = `${score} / ${max}`;
  progress($('resultProgress'), -1);
  const bar = $('ringBar');
  bar.style.stroke = color;
  bar.style.strokeDashoffset = 528;
  requestAnimationFrame(() => requestAnimationFrame(() => { bar.style.strokeDashoffset = 528 * (1 - percent / 100); }));

  const list = JSON.parse(localStorage.getItem('dq-history') || '[]');
  list.unshift({ date: new Date().toLocaleDateString('ru-RU'), level, emoji, score, max });
  localStorage.setItem('dq-history', JSON.stringify(list.slice(0, 20)));

  $('sentNote').textContent = '';
  const res = await post('/api/result', { initData, score, max, correct: correctCount, total: quiz.questions.length, history });
  if (res?.sentToChat) $('sentNote').textContent = 'Карточка с результатом отправлена тебе в чат с ботом.';
}

async function post(url, body) {
  try {
    const r = await fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
    return r.ok ? await r.json().catch(() => null) : null;
  } catch { return null; }
}

// ---------- wiring ----------

$('startBtn').onclick = startQuiz;
$('againBtn').onclick = startQuiz;
$('homeBtn').onclick = () => { renderHistory(); show('home'); };
$('nextBtn').onclick = next;
$('reportBtn').onclick = openReport;
$('reportSend').onclick = sendReport;
$('hintBtn').onclick = useHint;
$('numberSend').onclick = answerNumber;
$('numberInput').addEventListener('keydown', e => { if (e.key === 'Enter') answerNumber(); });
renderHistory();
fetch('/api/info').then(r => r.json()).then(info => { $('patch').textContent = `патч ${info.patch}`; }).catch(() => {});
