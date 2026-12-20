async function readJson(response) {
  const text = await response.text();
  const data = text ? JSON.parse(text) : null;
  if (!response.ok) {
    const message = data?.error || `Ошибка запроса (${response.status})`;
    throw new Error(message);
  }
  return data;
}

async function fetchWithTimeout(url, options, timeoutMs, timeoutMessage, externalSignal) {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort("timeout"), timeoutMs);
  const onExternalAbort = () => controller.abort("user");
  if (externalSignal) {
    if (externalSignal.aborted) {
      controller.abort("user");
    } else {
      externalSignal.addEventListener("abort", onExternalAbort, { once: true });
    }
  }
  try {
    return await readJson(
      await fetch(url, { ...options, signal: controller.signal })
    );
  } catch (err) {
    if (err?.name === "AbortError") {
      if (externalSignal?.aborted || controller.signal.reason === "user") {
        throw new Error("Генерация прервана.");
      }
      throw new Error(timeoutMessage);
    }
    throw err;
  } finally {
    clearTimeout(timer);
    externalSignal?.removeEventListener("abort", onExternalAbort);
  }
}

export async function getHealth() {
  return readJson(await fetch("/api/health"));
}

export async function getLlmProgress() {
  return readJson(await fetch("/api/llm/progress"));
}

export async function getNiches() {
  return readJson(await fetch("/api/niches"));
}

export async function selectQuestion(
  nicheId,
  generateNew,
  contextQuestion,
  questionId,
  timeoutMs = 205000,
  signal
) {
  return fetchWithTimeout(
    "/api/questions/select",
    {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        nicheId,
        generateNew: Boolean(generateNew),
        contextQuestion: contextQuestion || null,
        questionId: questionId || null
      })
    },
    generateNew ? timeoutMs : Math.min(timeoutMs, 20000),
    generateNew
      ? "Генерация слишком долгая. Нажмите «Прервать», если агент завис."
      : "Запрос слишком долгий. Попробуйте ещё раз.",
    signal
  );
}

export async function generateExpected(nicheId, text, timeoutMs = 205000, signal) {
  return fetchWithTimeout(
    "/api/questions/generate-expected",
    {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ nicheId, text })
    },
    timeoutMs,
    "Генерация ответа слишком долгая. Нажмите «Прервать», если агент завис.",
    signal
  );
}

export async function abortLlm() {
  try {
    await fetch("/api/llm/abort", { method: "POST" });
  } catch {
    /* best-effort: HTTP abort still cancels the in-flight request */
  }
}

export async function submitAnswer(attemptId, answer, timeoutMs = 205000) {
  return fetchWithTimeout(
    `/api/attempts/${attemptId}/answer`,
    {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ answer })
    },
    timeoutMs,
    "Оценка слишком долгая. Попробуйте ещё раз."
  );
}

export async function getExpectedAnswer(attemptId) {
  return readJson(await fetch(`/api/attempts/${attemptId}/expected`));
}

export async function getQuestionBank(nicheId) {
  const query = nicheId ? `?nicheId=${encodeURIComponent(nicheId)}` : "";
  return readJson(await fetch(`/api/questions${query}`));
}

export async function createBankQuestion(nicheId, text, expectedAnswer) {
  return readJson(
    await fetch("/api/questions", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ nicheId, text, expectedAnswer })
    })
  );
}

export async function updateBankQuestion(id, text, expectedAnswer) {
  return readJson(
    await fetch(`/api/questions/${id}`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ text, expectedAnswer })
    })
  );
}

export async function setQuestionFavorite(id, isFavorite) {
  return readJson(
    await fetch(`/api/questions/${id}/favorite`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ isFavorite: Boolean(isFavorite) })
    })
  );
}

export async function deleteBankQuestion(id) {
  const response = await fetch(`/api/questions/${id}`, { method: "DELETE" });
  if (!response.ok) {
    await readJson(response);
  }
}
