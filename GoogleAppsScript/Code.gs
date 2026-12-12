/**
 * Kiosk API (Google Apps Script web app)
 *
 * Sheets (created automatically by setup()):
 *   BrowserHistory : timestamp | deviceId | url | title
 *   BlockedDomains : domain | enabled      enabled=TRUE  -> blocked
 *                                          enabled=FALSE -> "un-blocked": the browser removes it from its block list
 *   BlockedKeywords: keyword | enabled     same meaning, for words in page titles
 *   Devices        : deviceId | lastSeen | status
 *
 * Setup: run setup() once, then Project Settings > Script properties > add API_KEY (any long random text),
 * then Deploy > New deployment > Web app (Execute as: Me, Who has access: Anyone).
 * Put the web app URL in the browser settings as SyncUrl and the same key as SyncApiKey.
 *
 * Reading rules (getRules / getBlocked) needs no key. EVERYTHING that writes needs &key=API_KEY.
 *
 * Quick control from any browser (GET), e.g. to bring a site back:
 *   <URL>?action=unblockDomain&domain=youtube.com/playables&key=KEY
 *   <URL>?action=blockDomain&domain=facebook.com&key=KEY
 *   <URL>?action=deleteDomain&domain=facebook.com&key=KEY        (remove the row)
 *   <URL>?action=unblockKeyword&keyword=play&key=KEY             (browser stops using the word)
 *   <URL>?action=blockKeyword&keyword=proxy&key=KEY
 *   <URL>?action=deleteKeyword&keyword=proxy&key=KEY
 * The same actions work as POST with a JSON body {"action": "...", "domain": "...", "key": "..."}.
 */
const CONFIG = {
  HISTORY_SHEET: "BrowserHistory",
  BLOCKED_SHEET: "BlockedDomains",
  KEYWORDS_SHEET: "BlockedKeywords",
  DEVICES_SHEET: "Devices"
};

const HEADERS = {
  BrowserHistory: ["timestamp", "deviceId", "url", "title"],
  BlockedDomains: ["domain", "enabled"],
  BlockedKeywords: ["keyword", "enabled"],
  Devices: ["deviceId", "lastSeen", "status"]
};

function setup() {
  Object.keys(HEADERS).forEach(name => getSheet(name));
}

function doGet(e) {
  try {
    const params = (e && e.parameter) || {};
    const action = params.action;

    if (action === "getBlocked") {
      return json({ success: true, domains: getRules().domains });
    }
    if (action === "getRules") {
      const r = getRules();
      return json({
        success: true,
        domains: r.domains,
        allowed: r.allowed,
        keywords: r.keywords,
        removedKeywords: r.removedKeywords
      });
    }
    if (action) {
      return json(handleAction(params));
    }
    return json({ success: true, message: "Kiosk API is running" });
  } catch (error) {
    return json({ success: false, error: error.message });
  }
}

function doPost(e) {
  try {
    const data = JSON.parse(e.postData.contents);
    return json(handleAction(data));
  } catch (error) {
    return json({ success: false, error: error.message });
  }
}

/** Shared by GET and POST. Every action here modifies data, so every action needs the key. */
function handleAction(data) {
  if (!checkKey(data.key)) {
    return { success: false, error: "Unauthorized" };
  }

  const lock = LockService.getScriptLock();
  lock.waitLock(20000);
  try {
    switch (data.action) {
      case "history":          saveHistory(data); break;
      case "heartbeat":        updateDevice(data.deviceId); break;
      case "blockDomain":      setRule(CONFIG.BLOCKED_SHEET, normalizeDomain(data.domain), true, normalizeDomain); break;
      case "unblockDomain":    setRule(CONFIG.BLOCKED_SHEET, normalizeDomain(data.domain), false, normalizeDomain); break;
      case "deleteDomain":     deleteRule(CONFIG.BLOCKED_SHEET, normalizeDomain(data.domain), normalizeDomain); break;
      case "blockKeyword":     setRule(CONFIG.KEYWORDS_SHEET, normalizeKeyword(data.keyword), true, normalizeKeyword); break;
      case "unblockKeyword":   setRule(CONFIG.KEYWORDS_SHEET, normalizeKeyword(data.keyword), false, normalizeKeyword); break;
      case "deleteKeyword":    deleteRule(CONFIG.KEYWORDS_SHEET, normalizeKeyword(data.keyword), normalizeKeyword); break;
      default:
        return { success: false, error: "Unknown action" };
    }
    return { success: true };
  } finally {
    lock.releaseLock();
  }
}

function checkKey(key) {
  const expected = PropertiesService.getScriptProperties().getProperty("API_KEY");
  // No key configured = writes are refused (so a forgotten setup is not an open door).
  return !!expected && String(key || "") === expected;
}

// ---------------- rules ----------------
function getRules() {
  const read = (sheetName, normalize) => {
    const on = [], off = [];
    getSheet(sheetName).getDataRange().getValues().slice(1).forEach(row => {
      const value = normalize(row[0]);
      if (!value) return;
      (row[1] === true || String(row[1]).toLowerCase() === "true" ? on : off).push(value);
    });
    return { on: on, off: off };
  };
  const d = read(CONFIG.BLOCKED_SHEET, normalizeDomain);
  const k = read(CONFIG.KEYWORDS_SHEET, normalizeKeyword);
  return { domains: d.on, allowed: d.off, keywords: k.on, removedKeywords: k.off };
}

// Same normalisation the browser uses: "https://www.YouTube.com/playables/" -> "youtube.com/playables"
function normalizeDomain(value) {
  let s = String(value || "").trim().toLowerCase();
  s = s.replace(/^[a-z]+:\/\//, "").replace(/^www\./, "").replace(/[?#].*$/, "").replace(/\/+$/, "");
  return s;
}

function normalizeKeyword(value) {
  return String(value || "").trim().toLowerCase();
}

function setRule(sheetName, value, enabled, normalize) {
  if (!value) throw new Error("Empty value");
  const sheet = getSheet(sheetName);
  const rows = sheet.getDataRange().getValues();
  for (let i = 1; i < rows.length; i++) {
    if (normalize(rows[i][0]) === value) {
      sheet.getRange(i + 1, 2).setValue(enabled);
      return;
    }
  }
  sheet.appendRow([value, enabled]);
}

function deleteRule(sheetName, value, normalize) {
  if (!value) throw new Error("Empty value");
  const sheet = getSheet(sheetName);
  const rows = sheet.getDataRange().getValues();
  for (let i = rows.length - 1; i >= 1; i--) {   // bottom-up so row numbers stay valid
    if (normalize(rows[i][0]) === value) sheet.deleteRow(i + 1);
  }
}

// ---------------- history / devices ----------------
function saveHistory(data) {
  const sheet = getSheet(CONFIG.HISTORY_SHEET);
  const records = Array.isArray(data.records) ? data.records : [data];

  const rows = records.map(record => [
    record.timestamp || new Date().toISOString(),
    data.deviceId || "",
    record.url || "",
    record.title || ""
  ]);

  if (rows.length > 0) {
    sheet.getRange(sheet.getLastRow() + 1, 1, rows.length, 4).setValues(rows);
  }
}

function updateDevice(deviceId) {
  const sheet = getSheet(CONFIG.DEVICES_SHEET);
  const rows = sheet.getDataRange().getValues();
  const now = new Date();

  for (let i = 1; i < rows.length; i++) {
    if (rows[i][0] === deviceId) {
      sheet.getRange(i + 1, 2, 1, 2).setValues([[now, "Online"]]);
      return;
    }
  }
  sheet.appendRow([deviceId, now, "Online"]);
}

// ---------------- helpers ----------------
function getSheet(name) {
  const ss = SpreadsheetApp.getActiveSpreadsheet();
  let sheet = ss.getSheetByName(name);
  if (!sheet) {
    sheet = ss.insertSheet(name);
    sheet.appendRow(HEADERS[name]);
  }
  return sheet;
}

function json(data) {
  return ContentService
    .createTextOutput(JSON.stringify(data))
    .setMimeType(ContentService.MimeType.JSON);
}
