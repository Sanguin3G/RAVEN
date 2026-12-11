import { render, screen, within } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { CompanyOverview } from "./CompanyOverview";
import type { DossierCompany, DossierProfile } from "./dossierTypes";

const company: DossierCompany = { id: "company-1", displayName: "Example JSC", country: "Vietnam" };

const baseProfile: DossierProfile = {
  id: "profile-1",
  aiProvider: "gemini",
  aiModel: "profile-model",
  promptTemplateVersion: "company-profile-v1",
  legalName: "CÔNG TY CỔ PHẦN EXAMPLE",
  registrationNumberOrTaxId: "0101248141",
  foundedYear: 2005,
  publicLinks: [],
  evidence: [
    { fieldPath: "legalName", sourceDocumentIds: ["registry"], quote: "CÔNG TY CỔ PHẦN EXAMPLE" },
    { fieldPath: "registrationNumberOrTaxId", sourceDocumentIds: ["registry"], quote: "0101248141" },
  ],
};

function renderOverview(profile: DossierProfile) {
  return render(<MemoryRouter><CompanyOverview company={company} profile={profile} /></MemoryRouter>);
}

describe("CompanyOverview verification", () => {
  beforeEach(() => {
    vi.stubGlobal("fetch", vi.fn(async () => new Response("[]", { status: 200 })));
  });

  it("warns prominently when the registry reports the company as closed", () => {
    renderOverview({ ...baseProfile, legalStatus: "Closed", legalStatusDetail: "Ngừng hoạt động và đã đóng MST", legalStatusAsOf: "2026-12-01T00:00:00Z" });

    const alert = screen.getByRole("alert");
    expect(within(alert).getByRole("heading")).toHaveTextContent("Registry reports this company as closed");
    expect(alert).toHaveTextContent("Ngừng hoạt động và đã đóng MST");
    expect(screen.getByText("Closed", { selector: "span" })).toBeInTheDocument();
  });

  it("shows no alert for an active company and says when status was never checked", () => {
    const { unmount } = renderOverview({ ...baseProfile, legalStatus: "Active" });
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
    expect(screen.getByText("Active")).toBeInTheDocument();
    unmount();

    renderOverview(baseProfile);
    expect(screen.getByText(/Not checked: no registry source yet/)).toBeInTheDocument();
  });

  it("reads registry status for an older profile that never recorded one", async () => {
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => String(input).endsWith("/verification")
      ? new Response(JSON.stringify({ registry: { status: "NotAtRegisteredAddress", statusDetail: "NNT không hoạt động tại địa chỉ đã đăng ký", retrievedAt: "2026-12-01T00:00:00Z", sourceDocumentId: "s1", sourceUrl: "https://masothue.com/0101248141", sourceKind: "BusinessDirectory" } }), { status: 200 })
      : new Response("[]", { status: 200 })));

    renderOverview(baseProfile);

    expect(await screen.findByRole("alert")).toHaveTextContent("NNT không hoạt động tại địa chỉ đã đăng ký");
    expect(screen.getByText("Not at registered address", { selector: "span" })).toBeInTheDocument();
  });

  it("lists rule-based verification checks with a summary", async () => {
    const checks = [
      { key: "registry-status", label: "Registry status", outcome: "Fail", detail: "Reported as closed.", sourceUrl: "https://masothue.com/0101248141" },
      { key: "independent-sources", label: "Independent coverage", outcome: "Warn", detail: "No stored news page mentions the company." },
      { key: "tax-code", label: "Tax code format", outcome: "Pass", detail: "0101248141 has a valid check digit." },
      { key: "domain-age", label: "Website domain age", outcome: "Unknown", detail: "The .vn registry offers no public RDAP lookup." },
    ];
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => String(input).endsWith("/verification")
      ? new Response(JSON.stringify({ registry: null, checks, checkedAt: "2026-12-11T00:00:00Z" }), { status: 200 })
      : new Response("[]", { status: 200 })));

    renderOverview(baseProfile);

    const panel = (await screen.findByRole("heading", { name: "Verification" })).closest("section")!;
    expect(panel).toHaveTextContent("1 failed · 1 warning · 1 passed · 1 not checked");
    expect(within(panel).getByRole("img", { name: "Failed" })).toBeInTheDocument();
    expect(within(panel).getByRole("link", { name: "Source" })).toHaveAttribute("href", "https://masothue.com/0101248141");
    expect(panel).toHaveTextContent("No AI is involved");
  });

  it("flags values that no cited source supports", () => {
    renderOverview(baseProfile);

    const founded = screen.getByText("Founded").parentElement!;
    expect(within(founded).getByText("Unverified")).toBeInTheDocument();
    const legalName = screen.getByText("Legal name").parentElement!;
    expect(within(legalName).queryByText("Unverified")).not.toBeInTheDocument();
    expect(within(legalName).getByTitle(/Source: .CÔNG TY CỔ PHẦN EXAMPLE./)).toBeInTheDocument();
  });
});
