import { useEffect, useMemo, useRef, useState } from "react";
import {
  abortLlm,
  createBankQuestion,
  deleteBankQuestion,
  generateExpected,
  getExpectedAnswer,
  getHealth,
  getLlmProgress,
  getNiches,
  getQuestionBank,
  selectQuestion,
  setQuestionFavorite,
  submitAnswer,
  updateBankQuestion
} from "./api.js";
import MarkdownField from "./MarkdownField.jsx";
import MarkdownView from "./MarkdownView.jsx";

const DEFAULT_NICHE = "csharp";

function verdictLabel(status) {
  if (status === "correct") return "Верно";
  if (status === "partial") return "Частично";
  if (status === "incorrect") return "Неверно";
  return "Без оценки";
}

function progressLabel(progress) {
  if (!progress || progress.phase === "idle") {
    return "";
  }

  const run = (progress.runStatus || "").toUpperCase();
  let phase = "Cursor CLI";
  if (progress.phase === "cli" || run === "CLI") {
    phase = "Cursor CLI выполняется";
  } else if (run === "XAI") {
    phase = "xAI HTTP";
  } else if (progress.phase === "creating" || run === "CREATING") {
    phase = "Запуск LLM";
  } else if (progress.phase === "running" || run === "RUNNING") {
    phase = "LLM выполняется";
  } else if (progress.phase === "polling") {
    phase = "Опрос статуса";
  } else if (progress.phase === "canceling") {
    phase = "Отмена leftover run";
  } else if (progress.phase === "timeout") {
    phase = "Таймаут";
  } else if (progress.phase === "canceled" || run === "CANCELED") {
    return `Прервано за ${formatElapsed(progress.elapsedSeconds)}.`;
  } else if (progress.phase === "finished") {
    return `Готово за ${formatElapsed(progress.elapsedSeconds)}.`;
  } else if (progress.phase === "error") {
    phase = "Ошибка LLM";
  }

  const status = run && run !== "POLLING" ? run.toLowerCase() : progress.phase;
  const elapsed = formatElapsed(progress.elapsedSeconds);
  const left = progress.remainingSeconds;
  const budget = progress.budgetSeconds;
  if (Number.isFinite(left) && Number.isFinite(budget) && budget > 0) {
    return `${phase} (status: ${status}). Прошло ${elapsed}. Осталось ~${left} с из ${budget} с.`;
  }

  return `${phase} (status: ${status}). Прошло ${elapsed}.`;
}

function looksLikeMarkdown(text) {
  if (!text || !text.trim()) {
    return false;
  }
  return /\|.+\||^#{1,6}\s|```|^\s*[-*]\s|\*\*[^*]+\*\*/m.test(text) || text.includes("\n\n");
}

function formatElapsed(seconds) {
  const s = Math.max(0, Math.round(Number(seconds) || 0));
  if (s < 60) {
    return `${s} с`;
  }
  const m = Math.floor(s / 60);
  const rest = s % 60;
  return `${m} мин ${rest} с`;
}

export default function App() {
  const [niches, setNiches] = useState([]);
  const [niche, setNiche] = useState(DEFAULT_NICHE);
  const [current, setCurrent] = useState(null);
  const [answer, setAnswer] = useState("");
  const [verdict, setVerdict] = useState(null);
  const [expected, setExpected] = useState(null);
  const [bank, setBank] = useState([]);
  const [addMode, setAddMode] = useState(false);
  const [editMode, setEditMode] = useState(false);
  const [addQuestion, setAddQuestion] = useState("");
  const [addExpected, setAddExpected] = useState("");
  const [editQuestion, setEditQuestion] = useState("");
  const [editExpected, setEditExpected] = useState("");
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [statusHint, setStatusHint] = useState("");
  const [progress, setProgress] = useState(null);
  const [pollSeconds, setPollSeconds] = useState(180);
  const [canAbort, setCanAbort] = useState(false);
  const [canSaveGenerated, setCanSaveGenerated] = useState(false);
  const abortRef = useRef(null);

  const nicheName = useMemo(
    () => niches.find((n) => n.id === niche)?.name || "C#",
    [niches, niche]
  );

  const selectedBankId = current?.bankQuestionId || "";
  const favoriteBank = useMemo(() => bank.filter((item) => item.isFavorite), [bank]);
  const otherBank = useMemo(() => bank.filter((item) => !item.isFavorite), [bank]);
  const currentIsFavorite = Boolean(
    bank.find((item) => item.id === selectedBankId)?.isFavorite
  );

  const llmTimeoutMs = (pollSeconds + 25) * 1000;

  useEffect(() => {
    getHealth()
      .then((h) => {
        if (h?.cursorPollSeconds) {
          setPollSeconds(h.cursorPollSeconds);
        }
      })
      .catch(() => {});
  }, []);

  useEffect(() => {
    if (!busy) {
      return undefined;
    }

    let stopped = false;
    const tick = async () => {
      try {
        const next = await getLlmProgress();
        if (!stopped) {
          setProgress(next);
        }
      } catch {
        /* progress is best-effort */
      }
    };
    tick();
    const id = setInterval(tick, 800);
    return () => {
      stopped = true;
      clearInterval(id);
    };
  }, [busy]);

  useEffect(() => {
    getNiches()
      .then((list) => {
        setNiches(list);
        if (list.some((n) => n.id === DEFAULT_NICHE)) {
          setNiche(DEFAULT_NICHE);
        } else if (list[0]) {
          setNiche(list[0].id);
        }
      })
      .catch((err) => setError(err.message));
  }, []);

  useEffect(() => {
    getQuestionBank(niche)
      .then((list) => setBank(list))
      .catch((err) => setError(err.message));
  }, [niche]);

  async function reloadBank() {
    const list = await getQuestionBank(niche);
    setBank(list);
    return list;
  }

  function resetAttemptFields() {
    setVerdict(null);
    setAnswer("");
    setExpected(null);
    setCanSaveGenerated(false);
  }

  function beginAbortable() {
    abortRef.current?.abort();
    abortRef.current = new AbortController();
    setCanAbort(true);
    return abortRef.current.signal;
  }

  async function onAbortGenerate() {
    abortRef.current?.abort();
    setStatusHint("Прерывание cursor-agent…");
    await abortLlm();
  }

  async function finishLlmCall(keepElapsed) {
    setCanAbort(false);
    abortRef.current = null;
    if (!keepElapsed) {
      setBusy(false);
      setStatusHint("");
      setProgress(null);
      return;
    }
    try {
      const last = await getLlmProgress();
      setProgress(last);
      if (last?.phase === "canceled" || (last?.runStatus || "").toUpperCase() === "CANCELED") {
        setStatusHint(`Прервано за ${formatElapsed(last.elapsedSeconds)}.`);
      } else if (Number.isFinite(last?.elapsedSeconds)) {
        setStatusHint(`Готово за ${formatElapsed(last.elapsedSeconds)}.`);
      }
    } catch {
      /* last progress is best-effort */
    } finally {
      setBusy(false);
    }
  }

  async function loadQuestion({ generateNew = false, questionId = null } = {}) {
    setBusy(true);
    setError("");
    setStatusHint(
      generateNew
        ? `Генерация: xAI HTTP, затем Cursor CLI при сбое (лимит CLI ~${pollSeconds} с). «Прервать» отменяет запрос.`
        : ""
    );
    resetAttemptFields();
    const signal = generateNew ? beginAbortable() : null;
    try {
      const question = await selectQuestion(
        niche,
        generateNew,
        current?.text,
        questionId,
        llmTimeoutMs,
        signal
      );
      setCurrent(question);
      setAddMode(false);
      setEditMode(false);
      await reloadBank();
    } catch (err) {
      setError(err.message);
    } finally {
      await finishLlmCall(generateNew);
    }
  }

  function onNicheChange(id) {
    if (id === niche) {
      return;
    }
    setNiche(id);
    setError("");
    setCurrent(null);
    resetAttemptFields();
    setAddMode(false);
    setEditMode(false);
  }

  async function onSubmitAnswer() {
    if (addMode || editMode || !current || !answer.trim()) {
      return;
    }
    setBusy(true);
    setError("");
    try {
      const result = await submitAnswer(current.attemptId, answer.trim(), llmTimeoutMs);
      setVerdict(result);
    } catch (err) {
      setError(err.message);
    } finally {
      await finishLlmCall(true);
    }
  }

  async function onShowExpected() {
    if (!current || addMode || editMode) {
      return;
    }
    setBusy(true);
    setError("");
    try {
      const result = await getExpectedAnswer(current.attemptId);
      setExpected(result.expectedAnswer);
    } catch (err) {
      setError(err.message);
    } finally {
      setBusy(false);
    }
  }

  function onStartAdd() {
    setAddMode(true);
    setEditMode(false);
    setAddQuestion("");
    setAddExpected("");
    setError("");
    resetAttemptFields();
  }

  function onCancelAdd() {
    setAddMode(false);
    setAddQuestion("");
    setAddExpected("");
    setError("");
  }

  async function onStartEdit() {
    if (!current?.bankQuestionId) {
      setError("Выберите вопрос из банка, чтобы изменить его.");
      return;
    }
    const item = bank.find((b) => b.id === current.bankQuestionId);
    let expectedText = item?.expectedAnswer || "";
    if (!expectedText.trim() && current.attemptId) {
      try {
        const result = await getExpectedAnswer(current.attemptId);
        expectedText = result.expectedAnswer || "";
      } catch {
        /* keep empty; user can type */
      }
    }
    setEditMode(true);
    setAddMode(false);
    setEditQuestion(current.text || item?.text || "");
    setEditExpected(expectedText);
    setError("");
    resetAttemptFields();
  }

  function onCancelEdit() {
    setEditMode(false);
    setEditQuestion("");
    setEditExpected("");
    setError("");
  }

  async function onGenerateExpected() {
    const text = (addMode ? addQuestion : current?.text || "").trim();
    if (editMode || !text) {
      setError(
        addMode
          ? "Введите текст вопроса, затем нажмите «Сгенерировать ответ»."
          : "Откройте вопрос из банка или введите новый, затем нажмите «Сгенерировать ответ»."
      );
      return;
    }

    setBusy(true);
    setError("");
    setStatusHint(`Генерация ответа: xAI HTTP, затем Cursor CLI при сбое (лимит CLI ~${pollSeconds} с). «Прервать» отменяет запрос.`);
    const signal = beginAbortable();
    try {
      const generated = await generateExpected(niche, text, llmTimeoutMs, signal);
      const expectedText = generated.expectedAnswer || "";
      if (addMode) {
        setAddExpected(expectedText);
        setCanSaveGenerated(false);
      } else {
        setAnswer(expectedText);
        setExpected(expectedText);
        setCanSaveGenerated(Boolean(current?.bankQuestionId && expectedText.trim()));
      }
    } catch (err) {
      setError(err.message);
    } finally {
      await finishLlmCall(true);
    }
  }

  async function onToggleFavorite() {
    const id = current?.bankQuestionId;
    if (!id) {
      setError("Выберите вопрос из банка, чтобы добавить в избранное.");
      return;
    }
    setBusy(true);
    setError("");
    try {
      await setQuestionFavorite(id, !currentIsFavorite);
      await reloadBank();
    } catch (err) {
      setError(err.message);
    } finally {
      setBusy(false);
    }
  }

  async function onSaveGeneratedExpected() {
    const id = current?.bankQuestionId;
    const questionText = (current?.text || "").trim();
    const expectedText = (expected || answer || "").trim();
    if (!id || !questionText || !expectedText) {
      setError("Нет сгенерированного эталона для сохранения.");
      return;
    }
    setBusy(true);
    setError("");
    try {
      await updateBankQuestion(id, questionText, expectedText);
      setCanSaveGenerated(false);
      setStatusHint("Сгенерированный ответ сохранён как эталон вопроса.");
      await reloadBank();
    } catch (err) {
      setError(err.message);
    } finally {
      setBusy(false);
    }
  }

  async function onSaveNewQuestion() {
    if (!addQuestion.trim() || !addExpected.trim()) {
      setError("Заполните поля «Вопрос» и «Ответ».");
      return;
    }
    setBusy(true);
    setError("");
    try {
      const created = await createBankQuestion(niche, addQuestion.trim(), addExpected.trim());
      setAddMode(false);
      setEditMode(false);
      setAddQuestion("");
      setAddExpected("");
      resetAttemptFields();
      const question = await selectQuestion(niche, false, null, created.id);
      setCurrent(question);
      await reloadBank();
    } catch (err) {
      setError(err.message);
    } finally {
      setBusy(false);
    }
  }

  async function onSaveEdit() {
    const id = current?.bankQuestionId;
    if (!id || !editQuestion.trim() || !editExpected.trim()) {
      setError("Заполните поля «Вопрос» и «Эталон».");
      return;
    }
    setBusy(true);
    setError("");
    try {
      await updateBankQuestion(id, editQuestion.trim(), editExpected.trim());
      setEditMode(false);
      setEditQuestion("");
      setEditExpected("");
      resetAttemptFields();
      const question = await selectQuestion(niche, false, null, id);
      setCurrent(question);
      await reloadBank();
    } catch (err) {
      setError(err.message);
    } finally {
      setBusy(false);
    }
  }

  async function onDeleteCurrent() {
    const id = current?.bankQuestionId;
    if (!id) {
      setError("Выберите вопрос из банка, чтобы удалить его.");
      return;
    }
    if (!window.confirm("Удалить этот вопрос из банка?")) {
      return;
    }
    setBusy(true);
    setError("");
    try {
      await deleteBankQuestion(id);
      setEditMode(false);
      setEditQuestion("");
      setEditExpected("");
      setCurrent(null);
      resetAttemptFields();
      await reloadBank();
    } catch (err) {
      setError(err.message);
    } finally {
      setBusy(false);
    }
  }

  const canAnswer = !addMode && !editMode && Boolean(current) && answer.trim().length > 0 && !busy;
  const canSaveNew = addMode && addQuestion.trim().length > 0 && addExpected.trim().length > 0 && !busy;
  const canSaveEdit = editMode && editQuestion.trim().length > 0 && editExpected.trim().length > 0 && !busy;
  const canEditCurrent = Boolean(current?.bankQuestionId) && !addMode && !editMode && !busy;
  const canGenerateExpected =
    !busy &&
    !editMode &&
    (addMode ? addQuestion.trim().length > 0 : Boolean(current?.text));
  const editorExpected = addMode ? addExpected : editExpected;

  return (
    <div className="page">
      <header className="hero">
        <p className="eyebrow">Образовательная площадка</p>
        <h1>LearnIT</h1>
        <p className="lead">
          Выберите нишу, откройте вопрос из банка или сгенерируйте новый. Эталон показывается как структурированный текст с кодом.
        </p>
      </header>

      <section className="card">
        <div className="toolbar">
          <label className="field">
            <span>Ниша</span>
            <select
              value={niche}
              onChange={(e) => onNicheChange(e.target.value)}
              disabled={busy}
            >
              {(niches.length ? niches : [{ id: DEFAULT_NICHE, name: "C#" }]).map((item) => (
                <option key={item.id} value={item.id}>
                  {item.name}
                </option>
              ))}
            </select>
          </label>
          <button type="button" className="primary" onClick={() => loadQuestion()} disabled={busy || addMode || editMode}>
            Случайный вопрос
          </button>
          <label className="field grow">
            <span>Вопрос из банка</span>
            <div className="bank-pick">
              <select
                value={selectedBankId}
                onChange={(e) => {
                  const id = e.target.value;
                  if (id) {
                    loadQuestion({ questionId: id });
                  }
                }}
                disabled={busy || addMode || editMode || bank.length === 0}
              >
                <option value="">Выберите вопрос…</option>
                {favoriteBank.length > 0 ? (
                  <optgroup label="Избранное">
                    {favoriteBank.map((item) => (
                      <option key={item.id} value={item.id}>
                        ★ {item.shortTitle}
                      </option>
                    ))}
                  </optgroup>
                ) : null}
                {otherBank.length > 0 ? (
                  <optgroup label={favoriteBank.length > 0 ? "Остальные" : "Все вопросы"}>
                    {otherBank.map((item) => (
                      <option key={item.id} value={item.id}>
                        {item.shortTitle}
                      </option>
                    ))}
                  </optgroup>
                ) : null}
              </select>
              <button
                type="button"
                className={currentIsFavorite ? "star on" : "star"}
                onClick={onToggleFavorite}
                disabled={busy || addMode || editMode || !current?.bankQuestionId}
                title={currentIsFavorite ? "Убрать из избранного" : "В избранное"}
              >
                {currentIsFavorite ? "★" : "☆"}
              </button>
            </div>
          </label>
          <button type="button" onClick={() => loadQuestion({ generateNew: true })} disabled={busy || addMode || editMode}>
            Сгенерировать новый вопрос
          </button>
          <button type="button" className="danger" onClick={onAbortGenerate} disabled={!canAbort}>
            Прервать
          </button>
          <button type="button" onClick={onStartAdd} disabled={busy || addMode || editMode}>
            Добавить вопрос
          </button>
        </div>
        <p className="hint">
          Ниша: <strong>{nicheName}</strong>. Сгенерированный вопрос сразу попадает в банк. Текущий вопрос: «Изменить» / «Удалить».
        </p>
        {statusHint ? <p className="hint">{statusHint}</p> : null}
        {busy && progressLabel(progress) ? <p className="hint">{progressLabel(progress)}</p> : null}
      </section>

      {error ? <div className="banner error">{error}</div> : null}

      <section className="card question">
        <h2>Вопрос</h2>
        {addMode ? (
          <label className="field block">
            <span>Текст вопроса</span>
            <MarkdownField
              rows={4}
              value={addQuestion}
              onChange={setAddQuestion}
              placeholder="Введите новый вопрос"
              disabled={busy}
            />
          </label>
        ) : editMode ? (
          <label className="field block">
            <span>Текст вопроса</span>
            <MarkdownField
              rows={4}
              value={editQuestion}
              onChange={setEditQuestion}
              placeholder="Текст вопроса"
              disabled={busy}
            />
          </label>
        ) : current ? (
          <>
            <MarkdownView>{current.text}</MarkdownView>
            {current.note ? <p className="note">{current.note}</p> : null}
            {current.wasGenerated ? <p className="tag">Сгенерирован</p> : <p className="tag">Из списка</p>}
          </>
        ) : (
          <p className="muted">Нажмите «Случайный вопрос», выберите пункт в списке или сгенерируйте новый.</p>
        )}

        <label className="field block">
          <span>{addMode || editMode ? "Эталонный ответ (Markdown)" : "Ответ"}</span>
          <MarkdownField
            rows={addMode || editMode ? 14 : 8}
            value={addMode ? addExpected : editMode ? editExpected : answer}
            onChange={addMode ? setAddExpected : editMode ? setEditExpected : setAnswer}
            placeholder={
              addMode || editMode
                ? "Развёрнутый эталон (можно Markdown: заголовки, таблицы, ```csharp). Вставка из браузера сохраняет таблицу и абзацы."
                : "Введите ответ. Вставка из браузера/документа сохраняет заголовки, списки и таблицы (Markdown)."
            }
            disabled={(!addMode && !editMode && !current) || busy}
          />
        </label>

        {(addMode || editMode) && editorExpected.trim() ? (
          <div className="preview">
            <strong>Предпросмотр эталона</strong>
            <MarkdownView>{editorExpected}</MarkdownView>
          </div>
        ) : null}

        {!addMode && !editMode && looksLikeMarkdown(answer) ? (
          <div className="preview">
            <strong>Предпросмотр ответа</strong>
            <MarkdownView>{answer}</MarkdownView>
          </div>
        ) : null}

        <div className="toolbar">
          <button type="button" className="primary" onClick={onSubmitAnswer} disabled={!canAnswer}>
            Ответить
          </button>
          <button type="button" onClick={onShowExpected} disabled={!current || busy || addMode || editMode}>
            Посмотреть ответ
          </button>
          <button type="button" onClick={onGenerateExpected} disabled={!canGenerateExpected}>
            Сгенерировать ответ
          </button>
          <button type="button" onClick={onStartEdit} disabled={!canEditCurrent}>
            Изменить
          </button>
          <button
            type="button"
            className="danger"
            onClick={onDeleteCurrent}
            disabled={busy || addMode || !current?.bankQuestionId}
          >
            Удалить
          </button>
          {addMode ? (
            <>
              <button type="button" className="primary" onClick={onSaveNewQuestion} disabled={!canSaveNew}>
                Сохранить вопрос
              </button>
              <button type="button" onClick={onCancelAdd} disabled={busy}>
                Отменить
              </button>
            </>
          ) : null}
          {editMode ? (
            <>
              <button type="button" className="primary" onClick={onSaveEdit} disabled={!canSaveEdit}>
                Сохранить изменения
              </button>
              <button type="button" onClick={onCancelEdit} disabled={busy}>
                Отменить
              </button>
            </>
          ) : null}
        </div>

        {expected && !addMode && !editMode ? (
          <div className="expected">
            <strong>Эталонный ответ</strong>
            <MarkdownView>{expected}</MarkdownView>
            {canSaveGenerated ? (
              <div className="toolbar">
                <button
                  type="button"
                  className="primary"
                  onClick={onSaveGeneratedExpected}
                  disabled={busy || !current?.bankQuestionId || !(expected || "").trim()}
                >
                  Сохранить сгенерированный ответ
                </button>
              </div>
            ) : null}
          </div>
        ) : null}

        {verdict && !addMode && !editMode ? (
          <div className={`verdict ${verdict.status}`}>
            <strong>{verdictLabel(verdict.status)}</strong>
            <MarkdownView>{verdict.text}</MarkdownView>
            <p className="muted">
              {verdict.usedLlm ? "Оценка через LLM." : "Локальная проверка без API-ключа."}
            </p>
          </div>
        ) : null}
      </section>
    </div>
  );
}
