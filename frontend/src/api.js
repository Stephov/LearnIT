async function readJson(response) {
  const text = await response.text();
  const data = text ? JSON.parse(text) : null;
  if (!response.ok) {
    const message = data?.error || `Ошибка запроса (${response.status})`;
    throw new Error(message);
  }
  return data;
}

export async function getNiches() {
  return readJson(await fetch("/api/niches"));
}

export async function selectQuestion(nicheId, generateNew, contextQuestion, questionId) {
  const timeoutMs = generateNew ? 40000 : 15000;
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), timeoutMs);
  try {
    return await readJson(
      await fetch("/api/questions/select", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        signal: controller.signal,
        body: JSON.stringify({
          nicheId,
          generateNew: Boolean(generateNew),
          contextQuestion: contextQuestion || null,
          questionId: questionId || null
        })
      })
    );
  } catch (err) {
    if (err?.name === "AbortError") {
      throw new Error(
        generateNew
          ? "Генерация слишком долгая. Незавершённый агент будет отменён — попробуйте ещё раз."
          : "Запрос слишком долгий. Попробуйте ещё раз."
      );
    }
    throw err;
  } finally {
    clearTimeout(timer);
  }
}

export async function submitAnswer(attemptId, answer) {
  return readJson(
    await fetch(`/api/attempts/${attemptId}/answer`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ answer })
    })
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
