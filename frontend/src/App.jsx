import { useEffect, useMemo, useState } from "react";
import {
  getExpectedAnswer,
  getNiches,
  getQuestionBank,
  selectQuestion,
  submitAnswer
} from "./api.js";

const DEFAULT_NICHE = "csharp";

function verdictLabel(status) {
  if (status === "correct") return "Верно";
  if (status === "partial") return "Частично";
  if (status === "incorrect") return "Неверно";
  return "Без оценки";
}

export default function App() {
  const [niches, setNiches] = useState([]);
  const [selectedNiche, setSelectedNiche] = useState(DEFAULT_NICHE);
  const [appliedNiche, setAppliedNiche] = useState(DEFAULT_NICHE);
  const [generateNew, setGenerateNew] = useState(false);
  const [current, setCurrent] = useState(null);
  const [answer, setAnswer] = useState("");
  const [verdict, setVerdict] = useState(null);
  const [expected, setExpected] = useState(null);
  const [bank, setBank] = useState([]);
  const [showBank, setShowBank] = useState(false);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);

  const appliedNicheName = useMemo(
    () => niches.find((n) => n.id === appliedNiche)?.name || "C#",
    [niches, appliedNiche]
  );

  useEffect(() => {
    getNiches()
      .then((list) => {
        setNiches(list);
        if (list.some((n) => n.id === DEFAULT_NICHE)) {
          setSelectedNiche(DEFAULT_NICHE);
          setAppliedNiche(DEFAULT_NICHE);
        } else if (list[0]) {
          setSelectedNiche(list[0].id);
          setAppliedNiche(list[0].id);
        }
      })
      .catch((err) => setError(err.message));
  }, []);

  async function onChooseNiche() {
    setAppliedNiche(selectedNiche);
    setError("");
    setCurrent(null);
    setAnswer("");
    setVerdict(null);
    setExpected(null);
    setShowBank(false);
  }

  async function onChooseQuestion() {
    setBusy(true);
    setError("");
    setVerdict(null);
    setAnswer("");
    setExpected(null);
    try {
      const question = await selectQuestion(
        appliedNiche,
        generateNew,
        current?.text
      );
      setCurrent(question);
    } catch (err) {
      setError(err.message);
    } finally {
      setBusy(false);
    }
  }

  async function onSubmitAnswer() {
    if (!current || !answer.trim()) {
      return;
    }
    setBusy(true);
    setError("");
    try {
      const result = await submitAnswer(current.attemptId, answer.trim());
      setVerdict(result);
    } catch (err) {
      setError(err.message);
    } finally {
      setBusy(false);
    }
  }

  async function onShowExpected() {
    if (!current) {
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
      const list = await getQuestionBank(appliedNiche);
      setBank(list);
      setShowBank(true);
    } catch (err) {
      setError(err.message);
    } finally {
      setBusy(false);
    }
  }

  const canAnswer = Boolean(current) && answer.trim().length > 0 && !busy;

  return (
    <div className="page">
      <header className="hero">
        <p className="eyebrow">Образовательная площадка</p>
        <h1>LearnIT</h1>
        <p className="lead">
          Выберите нишу, получите вопрос и проверьте ответ. Эталон можно открыть кнопкой «Посмотреть ответ».
        </p>
      </header>

      <section className="card">
        <div className="toolbar">
          <label className="field">
            <span>Ниша</span>
            <select
              value={selectedNiche}
              onChange={(e) => setSelectedNiche(e.target.value)}
            >
              {(niches.length ? niches : [{ id: DEFAULT_NICHE, name: "C#" }]).map((niche) => (
                <option key={niche.id} value={niche.id}>
                  {niche.name}
                </option>
              ))}
            </select>
          </label>
          <button type="button" onClick={onChooseNiche} disabled={busy}>
            Выбрать нишу
          </button>
          <button type="button" className="primary" onClick={onChooseQuestion} disabled={busy}>
            Выбрать вопрос
          </button>
          <label className="check">
            <input
              type="checkbox"
              checked={generateNew}
              onChange={(e) => setGenerateNew(e.target.checked)}
            />
            Новый вопрос
          </label>
        </div>
        <p className="hint">
          Текущая ниша: <strong>{appliedNicheName}</strong>
          {generateNew
            ? ". Будет сгенерирован похожий вопрос (LLM или запасной вариант, без повторов)."
            : ". Вопрос будет выбран из подготовленного списка."}
        </p>
      </section>

      {error ? <div className="banner error">{error}</div> : null}

      <section className="card question">
        <h2>Вопрос</h2>
        {current ? (
          <>
            <p className="question-text">{current.text}</p>
            {current.note ? <p className="note">{current.note}</p> : null}
            {current.wasGenerated ? <p className="tag">Сгенерирован</p> : <p className="tag">Из списка</p>}
          </>
        ) : (
          <p className="muted">Нажмите «Выбрать вопрос», чтобы начать.</p>
        )}

        <label className="field block">
          <span>Ответ</span>
          <textarea
            rows={6}
            value={answer}
            onChange={(e) => setAnswer(e.target.value)}
            placeholder="Введите ответ по вопросу"
            disabled={!current || busy}
          />
        </label>
        <div className="toolbar">
          <button type="button" className="primary" onClick={onSubmitAnswer} disabled={!canAnswer}>
            Ответить
          </button>
          <button type="button" onClick={onShowExpected} disabled={!current || busy}>
            Посмотреть ответ
          </button>
        </div>

        {expected ? (
          <div className="expected">
            <strong>Эталонный ответ</strong>
            <p>{expected}</p>
          </div>
        ) : null}

        {verdict ? (
          <div className={`verdict ${verdict.status}`}>
            <strong>{verdictLabel(verdict.status)}</strong>
            <p>{verdict.text}</p>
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
            <p className="muted">В этой нише пока нет подготовленных вопросов.</p>
          ) : (
            <ul className="history">
              {bank.map((item) => (
                <li key={item.id}>
                  <div className="history-head">
                    <span>{item.nicheName}</span>
                  </div>
                  <p className="question-text">{item.text}</p>
                  <p>
                    <strong>Ответ:</strong> {item.expectedAnswer}
                  </p>
                </li>
              ))}
            </ul>
          )
        ) : (
          <p className="muted">Банк вопросов скрыт, пока не нажмёте кнопку.</p>
        )}
      </section>
    </div>
  );
}
