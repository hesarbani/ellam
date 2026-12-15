import { notFound, redirect } from "next/navigation";
import { DataPage } from "@/components/data-page";
import { findPage, navigation } from "@/config/navigation";
import { CampaignPage } from "@/components/campaign-page";
import { CatalogPage } from "@/components/catalog-page";
import { PricingPage } from "@/components/pricing-page";
import { UsersPage } from "@/components/users-page";
import { SourcesPage } from "@/components/sources-page";
import { ContactsPage } from "@/components/contacts-page";
import { ContactQualityPage } from "@/components/contact-quality-page";
import { AuditPage } from "@/components/audit-page";
import { OpportunitiesPage } from "@/components/opportunities-page";
import { TasksPage } from "@/components/tasks-page";
import { JobsPage } from "@/components/jobs-page";
import { ApprovalsPage } from "@/components/approvals-page";
import { OverviewReport } from "@/components/overview-report";
import { SalesReport } from "@/components/sales-report";
import { CampaignBudgetsPage } from "@/components/campaign-budgets-page";
import { ContactPermissionsPage } from "@/components/contact-permissions-page";
import { KnowledgePage } from "@/components/knowledge-page";
import { AiSettingsPage } from "@/components/ai-settings-page";
import { BusinessCategoriesPage } from "@/components/business-categories-page";
import { SourceAdvertisementsPage } from "@/components/source-advertisements-page";
import { AdvertisementReviewsPage } from "@/components/advertisement-reviews-page";
import { CustomerSegmentsPage } from "@/components/customer-segments-page";
import { MarketResearchPage } from "@/components/market-research-page";
import { ChannelsReport } from "@/components/channels-report";
import { OperationalSettingsPage } from "@/components/operational-settings-page";
import { CommunicationsPage } from "@/components/communications-page";
export function generateStaticParams() {
  return navigation.flatMap((group) =>
    group.pages.map((page) => ({ section: group.slug, page: page.slug })),
  );
}
export default async function SectionPage({
  params,
}: {
  params: Promise<{ section: string; page: string }>;
}) {
  const { section, page } = await params;
  if (section === "discovery" && page === "sources")
    redirect("/contacts/sources");
  if (section === "discovery" && page === "plans")
    redirect("/contacts/sources");
  if (section === "discovery" && page === "runs")
    redirect("/operations/runs");
  const result = findPage(section, page);
  if (!result) notFound();
  if (section === "contacts" && page === "advertisement-reviews")
    return <AdvertisementReviewsPage />;
  if (section === "contacts" && page === "advertisements")
    return <SourceAdvertisementsPage />;
  if (section === "contacts" && page === "business-categories")
    return <BusinessCategoriesPage />;
  if (section === "products" && page === "knowledge") return <KnowledgePage />;
  if (section === "settings" && page === "integrations")
    return <AiSettingsPage />;
  if (section === "settings" && page === "workspace") return <OperationalSettingsPage mode="workspace" />;
  if (section === "settings" && page === "budgets") return <OperationalSettingsPage mode="budgets" />;
  if (section === "settings" && page === "policies") return <OperationalSettingsPage mode="policies" />;
  if (section === "reports" && page === "overview") return <OverviewReport />;
  if (section === "reports" && page === "sales") return <SalesReport />;
  if (section === "reports" && page === "channels") return <ChannelsReport />;
  if (section === "reports" && page === "costs") return <CampaignBudgetsPage />;
  if (section === "sales" && page === "campaigns") return <CampaignPage />;
  if (section === "messages" && page === "inbox") return <CommunicationsPage mode="inbox" />;
  if (section === "messages" && page === "drafts") return <CommunicationsPage mode="drafts" />;
  if (section === "messages" && page === "channels") return <CommunicationsPage mode="channels" />;
  if (section === "sales" && page === "opportunities")
    return <OpportunitiesPage />;
  if (section === "sales" && page === "tasks") return <TasksPage />;
  if (section === "products" && page === "pricing") return <PricingPage />;
  if (section === "products" && page === "catalog")
    return <CatalogPage type="products" />;
  if (section === "contacts" && page === "organizations")
    return <CatalogPage type="organizations" />;
  if (section === "contacts" && page === "people") return <ContactsPage />;
  if (section === "contacts" && page === "quality")
    return <ContactQualityPage />;
  if (section === "discovery" && page === "segments")
    return <CustomerSegmentsPage />;
  if (section === "discovery" && page === "research")
    return <MarketResearchPage />;
  if (section === "contacts" && page === "permissions")
    return <ContactPermissionsPage />;
  if (section === "settings" && page === "users") return <UsersPage />;
  if (section === "contacts" && page === "sources") return <SourcesPage />;
  if (section === "operations" && page === "runs") return <JobsPage />;
  if (section === "operations" && page === "errors")
    return <JobsPage errorsOnly />;
  if (section === "operations" && page === "approvals")
    return <ApprovalsPage />;
  if (section === "operations" && page === "audit") return <AuditPage />;
  return (
    <DataPage
      key={`${section}/${page}`}
      group={result.group}
      page={result.item}
    />
  );
}
