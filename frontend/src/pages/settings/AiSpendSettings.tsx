import { useEffect, useState } from "react";
import { Button } from "../../components/Button";
import { Panel } from "../../components/Panel";
import { getAiSpend, setAiSpendLimit, type AiSpend } from "../../api/aiSpend";
import styles from "../settings.module.css";

const usd = new Intl.NumberFormat("en-US", { style: "currency", currency: "USD", minimumFractionDigits: 2, maximumFractionDigits: 2 });
const count = new Intl.NumberFormat("en-US");

/** Monthly AI spend and the limit after which RAVEN refuses model calls. Saved on its own, apart from the settings draft. */
export function AiSpendSettings() {
  const [spend, setSpend] = useState<AiSpend | null>(null);
  const [limit, setLimit] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [loadFailed, setLoadFailed] = useState(false);
  const [saving, setSaving] = useState(false);
  const [saved, setSaved] = useState(false);

  useEffect(() => {
    let active = true;
    getAiSpend()
      .then((result) => { if (active) { setSpend(result); setLimit(result.monthlyLimitUsd?.toString() ?? ""); } })
      .catch(() => { if (active) setLoadFailed(true); });
    return () => { active = false; };
  }, []);

  async function save() {
    const trimmed = limit.trim();
    const value = trimmed === "" ? null : Number(trimmed);
    if (value !== null && (!Number.isFinite(value) || value < 0)) {
      setError("Enter an amount in US dollars, or leave it empty for no limit.");
      return;
    }
    setSaving(true);
    setError(null);
    setSaved(false);
    try {
      const result = await setAiSpendLimit(value);
      setSpend(result);
      setLimit(result.monthlyLimitUsd?.toString() ?? "");
      setSaved(true);
    } catch {
      setError("The limit could not be saved.");
    } finally {
      setSaving(false);
    }
  }

  const share = spend?.monthlyLimitUsd ? Math.min(1, spend.costUsd / spend.monthlyLimitUsd) : null;

  return (
    <Panel title="AI spending" eyebrow="GEMINI · THIS MONTH" className={styles.section}>
      <div className={styles.sectionIntro}>
        <p>Estimated from the tokens Gemini reports and its paid-tier list prices. A free-tier key is not billed; grounding searches and speech are not counted.</p>
      </div>
      {spend ? (
        <div className={styles.spendSummary}>
          <strong>{usd.format(spend.costUsd)}</strong>
          <span>{spend.monthlyLimitUsd !== null ? `of ${usd.format(spend.monthlyLimitUsd)} limit` : "no limit set"} · {count.format(spend.calls)} model calls · {count.format(spend.inputTokens)} input / {count.format(spend.outputTokens)} output tokens · {spend.month} (UTC)</span>
          {share !== null ? <meter min={0} max={1} value={share} aria-label="Share of monthly limit used" /> : null}
          {spend.limitReached ? <p role="alert" className={styles.modelWarning}>The limit is reached. RAVEN refuses AI steps until next month or until the limit is raised; registry and rule-based checks keep working.</p> : null}
        </div>
      ) : loadFailed ? <p className={styles.catalogNote}>This month's spend could not be loaded.</p> : null}
      <div className={styles.spendLimit}>
        <label htmlFor="ai-spend-limit">Monthly limit (USD)</label>
        <input id="ai-spend-limit" type="number" min={0} step="0.01" inputMode="decimal" placeholder="No limit" value={limit} onChange={(event) => { setLimit(event.target.value); setSaved(false); }} />
        <Button type="button" tone="secondary" onClick={() => void save()} loading={saving}>Save limit</Button>
        {saved ? <span role="status">Saved.</span> : null}
      </div>
      {error ? <p role="alert" className={styles.catalogNote}>{error}</p> : null}
    </Panel>
  );
}
