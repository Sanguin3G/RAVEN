import { CheckCircle, Question, WarningCircle, XCircle } from "@phosphor-icons/react";
import type { CompanyVerification, VerificationOutcome } from "../../api/verification";
import styles from "./company-workspace.module.css";

const outcomeIcon: Record<VerificationOutcome, typeof CheckCircle> = {
  Pass: CheckCircle,
  Warn: WarningCircle,
  Fail: XCircle,
  Unknown: Question,
};

const outcomeLabel: Record<VerificationOutcome, string> = {
  Pass: "Passed",
  Warn: "Warning",
  Fail: "Failed",
  Unknown: "Not checked",
};

function summarize(checks: NonNullable<CompanyVerification["checks"]>) {
  const count = (outcome: VerificationOutcome) => checks.filter(check => check.outcome === outcome).length;
  const parts = [
    count("Fail") && `${count("Fail")} failed`,
    count("Warn") && `${count("Warn")} warning${count("Warn") === 1 ? "" : "s"}`,
    count("Pass") && `${count("Pass")} passed`,
    count("Unknown") && `${count("Unknown")} not checked`,
  ].filter(Boolean);
  return parts.join(" · ");
}

/** Rule-based legitimacy checks. They flag risk; passing them does not prove a company is genuine. */
export function VerificationPanel({ verification }: { verification: CompanyVerification | null }) {
  const checks = verification?.checks ?? [];
  if (checks.length === 0) return null;

  return (
    <section className={styles.section} aria-labelledby="dossier-verification-heading">
      <div className={styles.sectionHeader}>
        <h2 id="dossier-verification-heading">Verification</h2>
        <span>{summarize(checks)}</span>
      </div>
      <ul className={styles.verificationList}>
        {checks.map(check => {
          const Icon = outcomeIcon[check.outcome];
          return (
            <li key={check.key} data-outcome={check.outcome}>
              <Icon className={styles.verificationIcon} weight="fill" aria-label={outcomeLabel[check.outcome]} role="img" />
              <div>
                <strong>{check.label}</strong>
                <p>
                  {check.detail}
                  {check.sourceUrl ? <> <a href={check.sourceUrl} target="_blank" rel="noreferrer">Source</a></> : null}
                </p>
              </div>
            </li>
          );
        })}
      </ul>
      <p className={styles.verificationNote}>
        Rule-based checks on the business registry, stored sources and domain records. No AI is involved. They flag risk; passing them does not prove a company is genuine.
      </p>
    </section>
  );
}
