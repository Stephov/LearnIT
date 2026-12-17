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
  return readJson(
    await fetch("/api/questions/select", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        nicheId,
        generateNew: Boolean(generateNew),
        contextQuestion: contextQuestion || null,
        questionId: questionId || null
      })
    })
  );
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
