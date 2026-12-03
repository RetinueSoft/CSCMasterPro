const API = "http://localhost:5080";
const statusEl = document.getElementById("status");
const fillBtn = document.getElementById("fill");
const resultEl = document.getElementById("result");

async function checkApi() {
  try {
    const res = await fetch(`${API}/health`);
    if (!res.ok) throw new Error(res.statusText);
    statusEl.textContent = "Connected to CSCMasterPro";
    statusEl.className = "status ok";
    fillBtn.disabled = false;
  } catch {
    statusEl.textContent = "CSCMasterPro is not running on this PC (localhost:5080).";
    statusEl.className = "status bad";
  }
}

fillBtn.addEventListener("click", async () => {
  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  // Phase 3: GET /api/fill?url=...&jobId=... returns { fieldMap, values } for the
  // active job and the field map matching this page. Until then, say so.
  const res = await fetch(`${API}/api/fill?url=${encodeURIComponent(tab.url)}`).catch(() => null);
  if (!res || !res.ok) {
    resultEl.textContent = "No field map for this page yet (record mode comes in Phase 3).";
    return;
  }
  const { fieldMap, values } = await res.json();
  const [{ result }] = await chrome.scripting.executeScript({
    target: { tabId: tab.id },
    func: cscproFillPage,
    args: [fieldMap, values],
  });
  resultEl.textContent =
    `Filled ${result.filled.length} field(s).` +
    (result.missing.length ? `\nCheck by hand: ${result.missing.join(", ")}` : "") +
    "\nType the CAPTCHA/OTP and press Submit yourself.";
});

checkApi();
