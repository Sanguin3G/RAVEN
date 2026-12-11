import { useEffect, useMemo, useRef, useState } from "react";
import { Link } from "react-router-dom";
import { safeExternalUrl } from "../../components/sources/sourceUtils";
import type { CoverageLevel, ResearchTarget } from "../../api/coverage";
import type { CompanyProfileVersion } from "../../types/profile";
import styles from "./company-workspace.module.css";
import { CompanyCoveragePanel } from "./CompanyCoveragePanel";
import { TargetedEnrichmentPanel } from "./TargetedEnrichmentPanel";
import type { DossierCompany, DossierCoverage, DossierLocation, DossierProfile } from "./dossierTypes";
import { getInvestigations, type Investigation } from "../../api/investigations";
import { getBriefings, type BriefingListItem } from "../../api/briefings";
import { getProfileReadiness, hasUsableAcceptedProfile } from "../../utils/profileReadiness";
import { getRuntimeConfig } from "../../api/system";
import { getCompanyVerification, type CompanyVerification } from "../../api/verification";
import { VerificationPanel } from "./VerificationPanel";
import { isAdverseStatus, isSupported, legalStatusLabels, quoteFor, type CompanyLegalStatus } from "../../utils/profileVerification";

export interface CompanyOverviewProps {
  company: DossierCompany;
  profile?: DossierProfile | null;
  coverage?: DossierCoverage | null;
  initialEnrichmentTargets?: ResearchTarget[];
  initialEnrichmentArtifactId?: string | null;
  initialManagedResearchInvestigationId?: string | null;
  openEnrichment?: boolean;
  onProfileConfirmed?: (profile: CompanyProfileVersion) => void;
  onOpenExternalResearch?: (targets: ResearchTarget[]) => void;
  onOpenBriefings?: () => void;
}

function UnknownValue() {
  return <span className={styles.unknown}>Not verified</span>;
}

function UnverifiedTag() {
  return <span className={styles.unverifiedTag} title="No cited source supports this value. Treat it as unconfirmed.">Unverified</span>;
}

/** Shows a value, its source quote on hover, or an "Unverified" tag when no source backs it. */
function FieldValue({ value, verified = true, quote }: { value?: number | string | null; verified?: boolean; quote?: string }) {
  if (value === null || value === undefined || value === "") return <UnknownValue />;
  if (!verified) return <>{value} <UnverifiedTag /></>;
  return quote ? <span className={styles.quotedValue} title={`Source: “${quote}”`}>{value}</span> : <>{value}</>;
}

/** Registry-reported standing. Adverse states are shown prominently because they change how every other fact should be read. */
interface RegistryStanding {
  status: CompanyLegalStatus;
  detail?: string | null;
  asOf?: string | null;
}

/**
 * Prefers the live registry read, which also covers profiles accepted before status was
 * recorded, and falls back to the status saved on the profile.
 */
function registryStanding(profile: DossierProfile, verification: CompanyVerification | null): RegistryStanding | null {
  const registry = verification?.registry;
  if (registry) return { status: registry.status, detail: registry.statusDetail, asOf: registry.retrievedAt };
  return profile.legalStatus ? { status: profile.legalStatus, detail: profile.legalStatusDetail, asOf: profile.legalStatusAsOf } : null;
}

function RegistryStatusBanner({ standing }: { standing: RegistryStanding | null }) {
  if (!standing || !isAdverseStatus(standing.status)) return null;
  const label = legalStatusLabels[standing.status];
  const asOf = standing.asOf ? new Date(standing.asOf).toLocaleDateString() : null;
  return (
    <section className={styles.registryAlert} role="alert" aria-labelledby="dossier-registry-alert-heading">
      <h2 id="dossier-registry-alert-heading">Registry reports this company as {label.toLowerCase()}</h2>
      <p>
        {standing.detail ? <>&ldquo;{standing.detail}&rdquo;</> : null}
        {asOf ? ` (checked ${asOf})` : null}. Confirm its standing before relying on this profile, and treat other facts as possibly out of date.
      </p>
    </section>
  );
}

function CompanyMapEmbed({ address }: { address?: string | null }) {
  const normalizedAddress = address?.trim();
  const [embedKey, setEmbedKey] = useState<string | null>(null);

  useEffect(() => {
    if (!normalizedAddress) return;
    let active = true;
    void getRuntimeConfig().then(config => {
      if (active) setEmbedKey(config.googleMapsEmbedApiKey?.trim() || null);
    }).catch(() => {
      if (active) setEmbedKey(null);
    });
    return () => { active = false; };
  }, [normalizedAddress]);

  if (!normalizedAddress) return null;

  const mapsSearchUrl = `https://www.google.com/maps/search/?api=1&query=${encodeURIComponent(normalizedAddress)}`;

  return (
    <div className={styles.companyMap}>
      {embedKey ? (
        <iframe
          className={styles.companyMapFrame}
          loading="lazy"
          referrerPolicy="no-referrer-when-downgrade"
          src={`https://www.google.com/maps/embed/v1/place?key=${encodeURIComponent(embedKey)}&q=${encodeURIComponent(normalizedAddress)}`}
          title={`Map for ${normalizedAddress}`}
        />
      ) : null}
      <a href={mapsSearchUrl} rel="noreferrer noopener" target="_blank">
        {embedKey ? "Open in Google Maps" : "View address in Google Maps"}
      </a>
    </div>
  );
}

function locationLabel(location: DossierLocation): string {
  return [location.name, location.address, location.country].filter(Boolean).join(" - ") || "Location not verified";
}

const targetLabels: Record<ResearchTarget, string> = {
  LegalIdentity: "legal identity", TaxRegistration: "tax registration", FoundedHistory: "founded history",
  Industry: "industry", EmployeeScale: "company scale", ProductsServices: "products and services",
  Markets: "markets", Leadership: "leadership", Locations: "locations",
};

function coverageLevel(response: DossierCoverage["response"] | undefined, target: ResearchTarget): CoverageLevel {
  return response?.items?.find((item) => item.target === target)?.level ?? "Missing";
}

function ResearchAction({ target, level, onClick }: { target: ResearchTarget; level: CoverageLevel; onClick: () => void }) {
  if (level !== "Missing" && level !== "Weak") return null;
  return <button className={styles.coverageAction} type="button" onClick={onClick}>{level === "Missing" ? `Find ${targetLabels[target]}` : `Strengthen ${targetLabels[target]}`}</button>;
}

export function CompanyOverview({ company, profile, coverage, onOpenBriefings, initialEnrichmentTargets, initialEnrichmentArtifactId, initialManagedResearchInvestigationId, openEnrichment = false, onProfileConfirmed, onOpenExternalResearch }: CompanyOverviewProps) {
  const [displayProfile, setDisplayProfile] = useState<DossierProfile | null | undefined>(profile);
  const [enrichmentTargets, setEnrichmentTargets] = useState<ResearchTarget[]>([]);
  const [enrichmentArtifactId, setEnrichmentArtifactId] = useState<string | null>(null);
  const [enrichmentManagedInvestigationId, setEnrichmentManagedInvestigationId] = useState<string | null>(null);
  const [pendingImprovements, setPendingImprovements] = useState<Investigation[]>([]);
  const [briefings, setBriefings] = useState<BriefingListItem[]>([]);
  const [enrichmentOpen, setEnrichmentOpen] = useState(false);
  const [verification, setVerification] = useState<CompanyVerification | null>(null);
  const autoOpenRef = useRef(false);
  const current = displayProfile || {};
  const profileReadiness = getProfileReadiness(displayProfile);
  const coverageItems = Array.isArray(coverage?.response?.items) ? coverage.response.items : [];
  const profileGapCount = coverage ? coverageItems.filter((item) => item.level === "Missing" || item.level === "Weak").length : undefined;
  const hasAcceptedProfile = hasUsableAcceptedProfile(displayProfile || profile, profileGapCount);

  useEffect(() => {
    let active = true;
    void Promise.all([getInvestigations(company.id).catch(() => []), getBriefings(company.id).catch(() => [])]).then(([loadedInvestigations, loadedBriefings]) => {
      if (!active) return;
      setPendingImprovements((Array.isArray(loadedInvestigations) ? loadedInvestigations : []).filter(item => item.purpose === "ProfileImprovement" && item.status === "Ready" && !item.appliedProfileVersionId && !item.profileImprovementLocked));
      setBriefings(Array.isArray(loadedBriefings) ? loadedBriefings : []);
    });
    return () => { active = false; };
  }, [company.id, displayProfile]);

  useEffect(() => setDisplayProfile(profile), [profile]);

  useEffect(() => {
    let active = true;
    void getCompanyVerification(company.id).then(result => { if (active) setVerification(result); }, () => undefined);
    return () => { active = false; };
  }, [company.id, displayProfile?.id]);

  useEffect(() => {
    if (!openEnrichment) {
      autoOpenRef.current = false;
      return;
    }
    if (autoOpenRef.current) return;
    autoOpenRef.current = true;
    const requestedTargets = initialEnrichmentTargets?.length ? initialEnrichmentTargets : gapTargetsFallback(profile, coverage);
    setEnrichmentTargets(requestedTargets);
    setEnrichmentArtifactId(initialEnrichmentArtifactId ?? null);
    setEnrichmentManagedInvestigationId(initialManagedResearchInvestigationId ?? null);
    setEnrichmentOpen(true);
  }, [openEnrichment, initialEnrichmentArtifactId, initialEnrichmentTargets, initialManagedResearchInvestigationId, profile, coverage]);

  const gapTargets = useMemo(() => {
    const all: ResearchTarget[] = ["LegalIdentity", "TaxRegistration", "FoundedHistory", "Industry", "EmployeeScale", "ProductsServices", "Markets", "Leadership", "Locations"];
    return all.filter((target) => {
      const level = coverageLevel(coverage?.response, target);
      return level === "Missing" || level === "Weak";
    });
  }, [coverage]);

  function beginEnrichment(targets: ResearchTarget[]) {
    setEnrichmentTargets(targets);
    setEnrichmentArtifactId(null);
    setEnrichmentManagedInvestigationId(null);
    setEnrichmentOpen(true);
  }

  function handleConfirmed(nextProfile: CompanyProfileVersion) {
    setDisplayProfile({
      ...nextProfile,
      publicLinks: nextProfile.publicLinks?.map((link) => link.url) ?? [],
    });
    onProfileConfirmed?.(nextProfile);
  }

  const summary = current.summary?.trim();
  const products = current.productsServices ?? [];
  const markets = current.markets ?? [];
  const leadership = current.leadership ?? [];
  const locations = current.locations ?? [];
  const links = current.publicLinks ?? [];
  const website = safeExternalUrl(current.website || company.website);
  const headquarters = current.headquarters || company.headquarters;
  const evidence = current.evidence;
  const verified = (...roots: string[]) => isSupported(evidence, ...roots);
  const standing = registryStanding(current, verification);
  const registryAsOf = standing?.asOf ? new Date(standing.asOf).toLocaleDateString() : null;

  return (
    <div className={styles.contentGrid} data-testid="dossier-overview">
      <div className={styles.sectionStack}>
        <RegistryStatusBanner standing={standing} />
        <section className={styles.section} aria-labelledby="dossier-about-heading">
          <div className={styles.sectionHeader}><h2 id="dossier-about-heading">About</h2><span>Accepted facts only</span></div>
          {summary ? <p className={styles.summary}>{summary}{!verified("summary") && <> <UnverifiedTag /></>}</p> : <p className={styles.summary}><UnknownValue /> - generate a profile from acquired evidence to add a grounded description.</p>}
        </section>

        <VerificationPanel verification={verification} />

        <section className={styles.section} aria-labelledby="dossier-glance-heading">
          <div className={styles.sectionHeader}><h2 id="dossier-glance-heading">At a glance</h2></div>
          <dl className={styles.atAGlance}>
            <div><dt>Founded</dt><dd><FieldValue value={current.foundedYear} verified={verified("foundedYear")} quote={quoteFor(evidence, "foundedYear")} /></dd></div>
            <div><dt>Employees / scale</dt><dd><FieldValue value={current.employeeCountRange || current.companySize || current.employeeCount} verified={verified("employeeCountRange", "companySize", "employeeCount")} /></dd></div>
            <div><dt>Headquarters</dt><dd><FieldValue value={headquarters} verified={Boolean(current.headquarters) && verified("headquarters")} quote={quoteFor(evidence, "headquarters")} /></dd></div>
            <div><dt>Industry</dt><dd><FieldValue value={current.primaryIndustry || company.industry} verified={Boolean(current.primaryIndustry) && verified("primaryIndustry")} /></dd></div>
            <div><dt>Country</dt><dd><FieldValue value={current.country || company.country} verified={Boolean(current.country) && verified("country")} /></dd></div>
          </dl>
          <CompanyMapEmbed address={headquarters} />
          <div className={styles.coverageActions}>
            <ResearchAction target="FoundedHistory" level={coverageLevel(coverage?.response, "FoundedHistory")} onClick={() => beginEnrichment(["FoundedHistory"])} />
            <ResearchAction target="EmployeeScale" level={coverageLevel(coverage?.response, "EmployeeScale")} onClick={() => beginEnrichment(["EmployeeScale"])} />
            <ResearchAction target="Industry" level={coverageLevel(coverage?.response, "Industry")} onClick={() => beginEnrichment(["Industry"])} />
          </div>
        </section>

        <section className={styles.section} aria-labelledby="dossier-products-heading">
          <div className={styles.sectionHeader}><h2 id="dossier-products-heading">Products and services</h2><span>{products.length ? `${products.length} listed` : "No verified entries"}{products.length > 0 && !verified("productsServices") && <> <UnverifiedTag /></>}</span></div>
          {products.length > 0 ? (
            <ul className={styles.plainList}>
              {products.map((product, index) => (
                <li key={`${product.name}-${index}`}><strong>{product.name}</strong>{(product.type || product.description) && <span>{[product.type, product.description].filter(Boolean).join(" - ")}</span>}</li>
              ))}
            </ul>
          ) : <p className={styles.contextNote}>No supported products or services were found in the accepted evidence.</p>}
          {products.length === 0 && <div className={styles.coverageActions}><ResearchAction target="ProductsServices" level={coverageLevel(coverage?.response, "ProductsServices")} onClick={() => beginEnrichment(["ProductsServices"])} /></div>}
        </section>

        <section className={styles.section} aria-labelledby="dossier-markets-heading">
          <div className={styles.sectionHeader}><h2 id="dossier-markets-heading">Markets and customer segments</h2><span>{markets.length ? `${markets.length} listed` : "No verified entries"}{markets.length > 0 && !verified("markets") && <> <UnverifiedTag /></>}</span></div>
          {markets.length > 0 ? (
            <ul className={styles.plainList}>
              {markets.map((market, index) => <li key={`${market.name}-${index}`}><strong>{market.name}</strong>{market.type && <span>{market.type}</span>}</li>)}
            </ul>
          ) : <p className={styles.contextNote}>No supported markets were found in the accepted evidence.</p>}
          {markets.length === 0 && <div className={styles.coverageActions}><ResearchAction target="Markets" level={coverageLevel(coverage?.response, "Markets")} onClick={() => beginEnrichment(["Markets"])} /></div>}
        </section>
      </div>

      <aside className={styles.contextStack} aria-label="Dossier context">
        {!hasAcceptedProfile ? <section className={styles.contextCard} aria-labelledby="dossier-profile-status-heading">
          <div className={styles.sectionHeader}><h2 id="dossier-profile-status-heading">This profile is not ready to improve</h2><span>{profileReadiness === "identity-only" ? "Identity-only profile" : "Incomplete profile"}</span></div>
          <p className={styles.contextNote}>{displayProfile ? "RAVEN preserved this profile row, but it has no supported research baseline. It cannot be used for Profile Improvement; create or repair the initial profile first." : "This company does not have an accepted Company Profile yet. You can still review the dossier, continue research, or open the workspace while evidence is being collected."}</p>
          <div className={styles.coverageActions}><Link className="button button--secondary" to={`/companies/new?refreshCompanyId=${encodeURIComponent(company.id)}`}>Refresh research</Link><Link className="button button--quiet" to="/companies?review=true">Review workspace</Link></div>
        </section> : null}
        <CompanyCoveragePanel coverage={coverage} />
        <section className={styles.contextCard} aria-labelledby="dossier-briefings-heading">
          <div className={styles.sectionHeader}><h2 id="dossier-briefings-heading">Research briefings</h2><span>{briefings.length}</span></div>
          {briefings.length ? <ul className={styles.plainList}>{briefings.slice(0, 3).map(brief => <li key={brief.id}><strong>{brief.title}</strong><span>Research through {new Date(brief.researchThrough).toLocaleDateString()}{brief.newerRelevantCount ? " · New research available" : ""}</span></li>)}</ul>
            : <p className={styles.contextNote}>Turn selected Investigations into focused, reusable company Briefings.</p>}
          <div className={styles.coverageActions}><button className="button button--secondary" type="button" onClick={onOpenBriefings}>{briefings.length ? "Open briefings" : "Create briefing"}</button></div>
        </section>
        <section className={styles.contextCard} aria-labelledby="dossier-improve-heading">
          <div className={styles.sectionHeader}><h2 id="dossier-improve-heading">Improve this profile</h2><span>{gapTargets.length ? gapTargets.length + " gap" + (gapTargets.length === 1 ? "" : "s") + " remain" : coverage?.response ? "No obvious gaps" : "Checking gaps"}</span></div>
          {!hasAcceptedProfile ? <>
            <p className={styles.contextNote}>Profile Improvement unlocks after RAVEN creates a supported profile baseline. The current row is preserved for review but is not actionable.</p>
            <div className={styles.coverageActions}><Link className="button button--secondary" to={`/companies/new?refreshCompanyId=${encodeURIComponent(company.id)}`}>Create or repair profile</Link></div>
          </> : pendingImprovements.length > 0 ? <>
            <p className={styles.contextNote}>New research is ready for {pendingImprovements[0].topics[0] || "profile review"}.{pendingImprovements.length > 1 ? ` ${pendingImprovements.length - 1} more Investigation(s) are ready.` : ""}</p>
            <div className={styles.coverageActions}><Link className="button button--secondary" to={"/companies/" + encodeURIComponent(company.id) + "?tab=investigations&research=" + encodeURIComponent(pendingImprovements[0].id)}>Review profile improvement</Link></div>
          </> : gapTargets.length > 0 ? <>
            <p className={styles.contextNote}>Targeted research adds evidence to selected gaps and preserves unrelated accepted fields.</p>
            <div className={styles.coverageActions}><button className="button button--secondary" type="button" onClick={() => beginEnrichment(gapTargets)}>Improve this profile</button></div>
          </> : <p className={styles.contextNote}>All tracked profile areas currently have supported coverage. Refresh research if the company information has changed.</p>}
        </section>
        <section className={styles.contextCard} aria-labelledby="dossier-identifiers-heading">
          <h2 id="dossier-identifiers-heading">Identifiers</h2>
          <dl className={styles.identifierList}>
            <div><dt>Legal name</dt><dd><FieldValue value={current.legalName || company.legalName} verified={Boolean(current.legalName) && verified("legalName")} quote={quoteFor(evidence, "legalName")} /></dd></div>
            <div><dt>Registration / tax ID</dt><dd><FieldValue value={current.registrationNumberOrTaxId || company.registrationNumber} verified={Boolean(current.registrationNumberOrTaxId) && verified("registrationNumberOrTaxId")} quote={quoteFor(evidence, "registrationNumberOrTaxId")} /></dd></div>
            <div><dt>Registry status</dt><dd>{standing
              ? <><span className={styles.statusPill} data-status={standing.status}>{legalStatusLabels[standing.status]}</span>{registryAsOf && <span className={styles.statusAsOf}> as of {registryAsOf}</span>}</>
              : <span className={styles.unknown}>Not checked: no registry source yet</span>}</dd></div>
            <div><dt>Official website</dt><dd>{website ? <a href={website} rel="noreferrer noopener" target="_blank">{website}</a> : <UnknownValue />}</dd></div>
          </dl>
          <div className={styles.coverageActions}><ResearchAction target="LegalIdentity" level={coverageLevel(coverage?.response, "LegalIdentity")} onClick={() => beginEnrichment(["LegalIdentity"])} /><ResearchAction target="TaxRegistration" level={coverageLevel(coverage?.response, "TaxRegistration")} onClick={() => beginEnrichment(["TaxRegistration"])} /></div>
        </section>

        <section className={styles.contextCard} aria-labelledby="dossier-leadership-heading">
          <h2 id="dossier-leadership-heading">Leadership{leadership.length > 0 && !verified("leadership") && <> <UnverifiedTag /></>}</h2>
          {leadership.length > 0 ? <ul className={styles.plainList}>{leadership.map((leader, index) => <li key={`${leader.name}-${index}`}><strong>{leader.name}</strong>{leader.title && <span>{leader.title}</span>}</li>)}</ul> : <p className={styles.contextNote}>No explicitly associated leaders were verified.</p>}
          {leadership.length === 0 && <div className={styles.coverageActions}><ResearchAction target="Leadership" level={coverageLevel(coverage?.response, "Leadership")} onClick={() => beginEnrichment(["Leadership"])} /></div>}
        </section>

        <section className={styles.contextCard} aria-labelledby="dossier-locations-heading">
          <h2 id="dossier-locations-heading">Locations{locations.length > 0 && !verified("locations") && <> <UnverifiedTag /></>}</h2>
          {locations.length > 0 ? <ul className={styles.plainList}>{locations.map((location, index) => <li key={`${locationLabel(location)}-${index}`}><strong>{locationLabel(location)}</strong>{location.type && <span>{location.type}</span>}</li>)}</ul> : <p className={styles.contextNote}>No operating locations were verified.</p>}
          {locations.length === 0 && <div className={styles.coverageActions}><ResearchAction target="Locations" level={coverageLevel(coverage?.response, "Locations")} onClick={() => beginEnrichment(["Locations"])} /></div>}
        </section>

        <section className={styles.contextCard} aria-labelledby="dossier-links-heading">
          <h2 id="dossier-links-heading">Public links</h2>
          {links.length || website ? <ul className={styles.linkList}>{website && <li><strong>Official website</strong><a href={website} rel="noreferrer noopener" target="_blank">{website}</a></li>}{links.map((link, index) => { const safeLink = safeExternalUrl(link); return safeLink ? <li key={`${safeLink}-${index}`}><strong>Public source</strong><a href={safeLink} rel="noreferrer noopener" target="_blank">{safeLink}</a></li> : null; })}</ul> : <p className={styles.contextNote}>No public links were verified.</p>}
        </section>
      </aside>
      <TargetedEnrichmentPanel company={company} profile={displayProfile} initialTargets={enrichmentTargets} initialMaterialArtifactId={enrichmentArtifactId} initialManagedResearchInvestigationId={enrichmentManagedInvestigationId} open={enrichmentOpen} onClose={() => setEnrichmentOpen(false)} onConfirmed={handleConfirmed} onOpenExternalResearch={onOpenExternalResearch} />
    </div>
  );
}

function gapTargetsFallback(profile: DossierProfile | null | undefined, coverage: DossierCoverage | null | undefined): ResearchTarget[] {
  const all: ResearchTarget[] = ["LegalIdentity", "TaxRegistration", "FoundedHistory", "Industry", "EmployeeScale", "ProductsServices", "Markets", "Leadership", "Locations"];
  const current = profile || {};
  const hasValue: Partial<Record<ResearchTarget, boolean>> = {
    LegalIdentity: Boolean(current.legalName),
    TaxRegistration: Boolean(current.registrationNumberOrTaxId),
    FoundedHistory: Boolean(current.foundedYear),
    Industry: Boolean(current.primaryIndustry),
    EmployeeScale: Boolean(current.companySize || current.employeeCount || current.employeeCountRange),
    ProductsServices: Boolean(current.productsServices?.length),
    Markets: Boolean(current.markets?.length),
    Leadership: Boolean(current.leadership?.length),
    Locations: Boolean(current.locations?.length),
  };
  const gaps = all.filter((target) => {
    const level = coverage?.response?.items?.find((item) => item.target === target)?.level;
    return level === "Missing" || level === "Weak" || (level === undefined && !hasValue[target]);
  });
  return gaps;
}
