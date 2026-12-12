/**
 * Mirrors the API's evidence rules: a profile value is verified only when an
 * evidence entry for its field cites at least one source. Unsourced values are
 * shown, but flagged, and never count toward profile readiness.
 */
export interface EvidenceRef {
  fieldPath: string;
  sourceDocumentIds: string[];
  quote?: string | null;
}

export type CompanyLegalStatus = "Unknown" | "Active" | "Suspended" | "NotAtRegisteredAddress" | "Closed";

const aliasPrefixes = ["identity.", "classification.", "profile."];

/** "productsServices[0].name" -> "productsServices"; "identity.legalName" -> "legalName". */
export function fieldRoot(fieldPath: string): string {
  let path = fieldPath.trim();
  const prefix = aliasPrefixes.find(candidate => path.toLowerCase().startsWith(candidate));
  if (prefix) path = path.slice(prefix.length);
  if (path === "registrationNumber") return "registrationNumberOrTaxId";
  const end = path.search(/[[.]/);
  return end < 0 ? path : path.slice(0, end);
}

export function isSupported(evidence: EvidenceRef[] | null | undefined, ...roots: string[]): boolean {
  return (evidence ?? []).some(item => item.sourceDocumentIds.length > 0 && roots.includes(fieldRoot(item.fieldPath)));
}

export function quoteFor(evidence: EvidenceRef[] | null | undefined, root: string): string | undefined {
  return (evidence ?? []).find(item => fieldRoot(item.fieldPath) === root && item.quote)?.quote ?? undefined;
}

export const legalStatusLabels: Record<CompanyLegalStatus, string> = {
  Active: "Active",
  Suspended: "Suspended",
  NotAtRegisteredAddress: "Not at registered address",
  Closed: "Closed",
  Unknown: "Unrecognized status",
};

/** Statuses that should stop a reader from trusting the rest of the profile at face value. */
export function isAdverseStatus(status: CompanyLegalStatus | null | undefined): boolean {
  return status === "Suspended" || status === "NotAtRegisteredAddress" || status === "Closed";
}
