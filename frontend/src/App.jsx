import { useEffect, useMemo, useState } from "react";
import {
  createBankQuestion,
  deleteBankQuestion,
  generateExpected,
  getExpectedAnswer,
  getHealth,
  getLlmProgress,
  getNiches,
  getQuestionBank,
  selectQuestion,
  submitAnswer,
  updateBankQuestion
} from "./api.js";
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
  } else if (progress.phase === "creating" || run === "CREATING") {
    phase = "Запуск CLI";
  } else if (progress.phase === "running" || run === "RUNNING") {
    phase = "Cursor CLI выполняется";
  } else if (progress.phase === "polling") {
    phase = "Опрос статуса";
  } else if (progress.phase === "canceling") {
    phase = "Отмена leftover run";
  } else if (progress.phase === "timeout") {
    phase = "Таймаут";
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
  const [showBank, setShowBank] = useState(false);
  const [drafts, setDrafts] = useState({});
  const [addMode, setAddMode] = useState(false);
  const [addQuestion, setAddQuestion] = useState("");
  const [addExpected, setAddExpected] = useState("");
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [statusHint, setStatusHint] = useState("");
  const [progress, setProgress] = useState(null);
  const [pollSeconds, setPollSeconds] = useState(18000);

  const nicheName = useMemo(
    () => niches.find((n) => n.id === niche)?.name || "C#",
    [niches, niche]
  );

  const selectedBankId = current?.bankQuestionId || "";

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
      .then((list) => {
        setBank(list);
        setDrafts(draftsFromBank(list));
      })
      .catch((err) => setError(err.message));
  }, [niche]);

  function draftsFromBank(list) {
    const next = {};
    for (const item of list) {
      next[item.id] = { text: item.text, expectedAnswer: item.expectedAnswer };
    }
    return next;
  }

  async function reloadBank() {
    const list = await getQuestionBank(niche);
    setBank(list);
    setDrafts(draftsFromBank(list));
    return list;
  }

  function resetAttemptFields() {
    setVerdict(null);
    setAnswer("");
    setExpected(null);
  }

  async function finishLlmCall(keepElapsed) {
    if (!keepElapsed) {
      setBusy(false);
      setStatusHint("");
      setProgress(null);
      return;
    }
    try {
      const last = await getLlmProgress();
      setProgress(last);
      if (Number.isFinite(last?.elapsedSeconds)) {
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
        ? `Генерация через Cursor CLI (лимит ~${pollSeconds} с).`
        : ""
    );
    resetAttemptFields();
    try {
      const question = await selectQuestion(
        niche,
        generateNew,
        current?.text,
        questionId,
        llmTimeoutMs
      );
      setCurrent(question);
      setAddMode(false);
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
    setShowBank(false);
    setAddMode(false);
  }

  async function onSubmitAnswer() {
    if (addMode || !current || !answer.trim()) {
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
    if (!current || addMode) {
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

  async function onShowBank() {
    setBusy(true);
    setError("");
    try {
      await reloadBank();
      setShowBank(true);
    } catch (err) {
      setError(err.message);
    } finally {
      setBusy(false);
    }
  }

  function onStartAdd() {
    setAddMode(true);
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

  async function onGenerateExpected() {
    const text = addQuestion.trim();
    if (!addMode || !text) {
      setError("В режиме «Добавить вопрос» введите текст, затем нажмите «Сгенерировать ответ».");
      return;
    }

    setBusy(true);
    setError("");
    setStatusHint(`Генерация ответа через Cursor CLI (лимит ~${pollSeconds} с).`);
    try {
      const saved = await generateExpected(niche, text, llmTimeoutMs);
      setAddMode(false);
      setAddQuestion("");
      setAddExpected("");
      resetAttemptFields();
      const question = await selectQuestion(niche, false, null, saved.id, llmTimeoutMs);
      setCurrent(question);
      setExpected(saved.expectedAnswer);
      await reloadBank();
    } catch (err) {
      setError(err.message);
    } finally {
      await finishLlmCall(true);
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

  async function onSaveQuestion(id) {
    const draft = drafts[id];
    if (!draft?.text.trim() || !draft?.expectedAnswer.trim()) {
      setError("Вопрос и эталонный ответ не могут быть пустыми.");
      return;
    }
    setBusy(true);
    setError("");
    try {
      await updateBankQuestion(id, draft.text.trim(), draft.expectedAnswer.trim());
      const list = await reloadBank();
      if (current?.bankQuestionId === id) {
        const updated = list.find((item) => item.id === id);
        if (updated) {
          setCurrent({ ...current, text: updated.text });
          setExpected(null);
        }
      }
    } catch (err) {
      setError(err.message);
    } finally {
      setBusy(false);
    }
  }

  async function onDeleteQuestion(id) {
    if (!window.confirm("Удалить этот вопрос из банка?")) {
      return;
    }
    setBusy(true);
    setError("");
    try {
      await deleteBankQuestion(id);
      await reloadBank();
      if (current?.bankQuestionId === id) {
        setCurrent(null);
        resetAttemptFields();
      }
    } catch (err) {
      setError(err.message);
    } finally {
      setBusy(false);
    }
  }

  function updateDraft(id, field, value) {
    setDrafts((prev) => ({
      ...prev,
      [id]: { ...prev[id], [field]: value }
    }));
  }

  const canAnswer = !addMode && Boolean(current) && answer.trim().length > 0 && !busy;
  const canSaveNew = addMode && addQuestion.trim().length > 0 && addExpected.trim().length > 0 && !busy;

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
          <button type="button" className="primary" onClick={() => loadQuestion()} disabled={busy || addMode}>
            Случайный вопрос
          </button>
          <label className="field grow">
            <span>Вопрос из банка</span>
            <select
              value={selectedBankId}
              onChange={(e) => {
                const id = e.target.value;
                if (id) {
                  loadQuestion({ questionId: id });
                }
              }}
              disabled={busy || addMode || bank.length === 0}
            >
              <option value="">Выберите вопрос…</option>
              {bank.map((item) => (
                <option key={item.id} value={item.id}>
                  {item.shortTitle}
                </option>
              ))}
            </select>
          </label>
          <button type="button" onClick={() => loadQuestion({ generateNew: true })} disabled={busy || addMode}>
            Сгенерировать новый вопрос
          </button>
          <button type="button" onClick={onStartAdd} disabled={busy || addMode}>
            Добавить вопрос
          </button>
        </div>
        <p className="hint">
          Ниша: <strong>{nicheName}</strong>. Сгенерированный вопрос сразу попадает в банк.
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
            <textarea
              rows={4}
              value={addQuestion}
              onChange={(e) => setAddQuestion(e.target.value)}
              placeholder="Введите новый вопрос"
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
          <span>{addMode ? "Ответ (эталон)" : "Ответ"}</span>
          <textarea
            rows={addMode ? 14 : 6}
            value={addMode ? addExpected : answer}
            onChange={(e) => (addMode ? setAddExpected(e.target.value) : setAnswer(e.target.value))}
            placeholder={addMode ? "Развёрнутый эталон (можно Markdown: заголовки, таблицы, ```csharp)" : "Введите ответ по вопросу"}
            disabled={(!addMode && !current) || busy}
          />
        </label>

        {addMode && addExpected.trim() ? (
          <div className="preview">
            <strong>Предпросмотр эталона</strong>
            <MarkdownView>{addExpected}</MarkdownView>
          </div>
        ) : null}

        <div className="toolbar">
          <button type="button" className="primary" onClick={onSubmitAnswer} disabled={!canAnswer}>
            Ответить
          </button>
          <button type="button" onClick={onShowExpected} disabled={!current || busy || addMode}>
            Посмотреть ответ
          </button>
          <button
            type="button"
            onClick={onGenerateExpected}
            disabled={busy || !addMode || !addQuestion.trim()}
          >
            Сгенерировать ответ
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
        </div>

        {expected && !addMode ? (
          <div className="expected">
            <strong>Эталонный ответ</strong>
            <MarkdownView>{expected}</MarkdownView>
          </div>
        ) : null}

        {verdict && !addMode ? (
          <div className={`verdict ${verdict.status}`}>
            <strong>{verdictLabel(verdict.status)}</strong>
            <MarkdownView>{verdict.text}</MarkdownView>
            <p className="muted">
              {verdict.usedLlm ? "Оценка через LLM." : "Локальная проверка без API-ключа."}
            </p>
          </div>
        ) : null}
      </section>

      <section className="card">
        <div className="toolbar">
          <button type="button" onClick={onShowBank} disabled={busy}>
            Показать все вопросы
          </button>
        </div>
        {showBank ? (
          bank.length === 0 ? (
            <p className="muted">В этой нише пока нет подготовленных вопросов. Нажмите «Добавить вопрос».</p>
          ) : (
            <ul className="history">
              {bank.map((item) => {
                const draft = drafts[item.id] || { text: item.text, expectedAnswer: item.expectedAnswer };
                return (
                  <li key={item.id}>
                    <div className="history-head">
                      <span>{item.shortTitle}</span>
                    </div>
                    <label className="field block">
                      <span>Вопрос</span>
                      <textarea
                        rows={3}
                        value={draft.text}
                        onChange={(e) => updateDraft(item.id, "text", e.target.value)}
                        disabled={busy}
                      />
                    </label>
                    <label className="field block">
                      <span>Эталонный ответ (Markdown)</span>
                      <textarea
                        rows={8}
                        value={draft.expectedAnswer}
                        onChange={(e) => updateDraft(item.id, "expectedAnswer", e.target.value)}
                        disabled={busy}
                      />
                    </label>
                    <div className="preview">
                      <strong>Предпросмотр</strong>
                      <MarkdownView>{draft.expectedAnswer}</MarkdownView>
                    </div>
                    <div className="toolbar">
                      <button type="button" className="primary" onClick={() => onSaveQuestion(item.id)} disabled={busy}>
                        Сохранить
                      </button>
                      <button type="button" className="danger" onClick={() => onDeleteQuestion(item.id)} disabled={busy}>
                        Удалить
                      </button>
                    </div>
                  </li>
                );
              })}
            </ul>
          )
        ) : (
          <p className="muted">Банк вопросов скрыт, пока не нажмёте кнопку.</p>
        )}
      </section>
    </div>
  );
}
