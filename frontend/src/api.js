async function readJson(response) {
  const text = await response.text();
  const data = text ? JSON.parse(text) : null;
  if (!response.ok) {
    const message = data?.error || `Ошибка запроса (${response.status})`;
    throw new Error(message);
  }
  return data;
}

async function fetchWithTimeout(url, options, timeoutMs, timeoutMessage) {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), timeoutMs);
  try {
    return await readJson(
      await fetch(url, { ...options, signal: controller.signal })
    );
  } catch (err) {
    if (err?.name === "AbortError") {
      throw new Error(timeoutMessage);
    }
    throw err;
  } finally {
    clearTimeout(timer);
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

export async function selectQuestion(nicheId, generateNew, contextQuestion, questionId, timeoutMs = 15000) {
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
      ? "Генерация слишком долгая. Если агент ещё RUNNING — подождите и нажмите ещё раз, run не отменяется."
      : "Запрос слишком долгий. Попробуйте ещё раз."
  );
}

export async function generateExpected(nicheId, text, timeoutMs = 18025000) {
  return fetchWithTimeout(
    "/api/questions/generate-expected",
    {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ nicheId, text })
    },
    timeoutMs,
    "Генерация ответа слишком долгая. Если агент ещё RUNNING — подождите и нажмите ещё раз, run не отменяется."
  );
}

export async function submitAnswer(attemptId, answer, timeoutMs = 18025000) {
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

export async function deleteBankQuestion(id) {
  const response = await fetch(`/api/questions/${id}`, { method: "DELETE" });
  if (!response.ok) {
    await readJson(response);
  }
}
