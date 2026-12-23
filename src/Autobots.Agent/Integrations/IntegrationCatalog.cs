namespace Autobots.Agent.Integrations;

/// <param name="Command">For a stdio server: the program that starts it. Null for a remote server.</param>
public sealed record CatalogIntegration(string Id, string Name, string Description, string Transport, string? Url, string? Command = null, IReadOnlyList<string>? Args = null);

/// <summary>
/// The MCP servers that a person can add with one click. This is product data: a new server is a new row here.
/// A person can also add any other server by its address.
/// </summary>
public static class IntegrationCatalog
{
    public const string Http = "http";
    public const string Stdio = "stdio";
    public const string Computer = "computer";
    public const string OpenApi = "openapi";
    public const string GraphQl = "graphql";

    public static readonly IReadOnlyList<CatalogIntegration> All =
    [
        Mcp("gmail", "Gmail", "https://gmailmcp.googleapis.com/mcp/v1", "Connect to Gmail."),
        Mcp("google-calendar", "Google Calendar", "https://calendarmcp.googleapis.com/mcp/v1", "View and schedule calendar events."),
        Mcp("google-drive", "Google Drive", "https://drivemcp.googleapis.com/mcp/v1", "Search and read Drive files."),
        Mcp("google-docs", "Google Docs", "https://docsmcp.googleapis.com/mcp/v1", "Read and edit documents."),
        Mcp("google-sheets", "Google Sheets", "https://sheetsmcp.googleapis.com/mcp/v1", "Read and edit spreadsheets."),
        Mcp("google-slides", "Google Slides", "https://slidesmcp.googleapis.com/mcp/v1", "Read and edit presentations."),
        Mcp("google-tasks", "Google Tasks", "https://tasksmcp.googleapis.com/mcp/v1", "Manage task lists and tasks."),
        Mcp("google-chat", "Google Chat", "https://chatmcp.googleapis.com/mcp/v1", "Read and send Chat messages."),
        Mcp("slack", "Slack", "https://mcp.slack.com/mcp", "Search messages and work with Slack."),
        new("notion", "Notion", "Read and write the pages of a Notion workspace.", Http, "https://mcp.notion.com/mcp"),
        new("linear", "Linear", "Find and update issues in Linear.", Http, "https://mcp.linear.app/mcp"),
        new("sentry", "Sentry", "Read the errors of a Sentry project.", Http, "https://mcp.sentry.dev/mcp"),
        Mcp("meta-ads", "Meta Ads", "https://mcp.facebook.com/ads", "Manage ad campaigns and audiences."),
        Mcp("whatsapp-business", "WhatsApp Business", "https://mcp.facebook.com/whatsapp_business_tools", "Manage business messages and templates."),
        Mcp("meta-developer-tools", "Meta Developer Tools", "https://mcp.facebook.com/devtools", "Work with Meta apps and webhooks."),
        Mcp("google-search-console", "Google Search Console", "https://searchconsole.googleapis.com/mcp", "Query search and site performance."),
        Mcp("google-analytics", "Google Analytics", "https://analyticsdata.googleapis.com/mcp/v1", "Query analytics reports."),
        Mcp("google-bigquery", "BigQuery", "https://bigquery.googleapis.com/mcp", "Explore datasets and run queries."),
        Mcp("google-maps", "Google Maps", "https://mapstools.googleapis.com/mcp", "Search places and routes."),
        Mcp("figma", "Figma", "https://mcp.figma.com/mcp", "Inspect designs and components."),
        Mcp("vercel", "Vercel", "https://mcp.vercel.com", "Manage projects and deployments."),
        Mcp("gitlab", "GitLab", "https://gitlab.com/api/v4/mcp", "Work with repositories and merge requests."),
        Mcp("intercom", "Intercom", "https://mcp.intercom.com/mcp", "Search conversations and help articles."),
        Mcp("dropbox", "Dropbox", "https://mcp.dropbox.com/mcp", "Search and manage files."),
        Mcp("mailchimp", "Mailchimp", "https://mcp.mailchimp.com/mcp", "Manage audiences and campaigns."),
        Mcp("square", "Square", "https://mcp.squareup.com/mcp", "Work with payments, catalog, and orders."),
        Mcp("atlassian", "Atlassian", "https://mcp.atlassian.com/v1/mcp", "Work with Jira and Confluence."),
        Mcp("asana", "Asana", "https://mcp.asana.com/v2/mcp", "Manage tasks and projects."),
        Mcp("hubspot", "HubSpot", "https://mcp.hubspot.com", "Work with contacts, companies, and deals."),
        Mcp("stripe", "Stripe", "https://mcp.stripe.com", "Look up customers, payments, and subscriptions."),
        Mcp("monday", "monday.com", "https://mcp.monday.com/mcp", "Manage boards and items."),
        Mcp("clickup", "ClickUp", "https://mcp.clickup.com/mcp", "Manage tasks, docs, and lists."),
        Mcp("airtable", "Airtable", "https://mcp.airtable.com/mcp", "Read and update bases and records."),
        Mcp("todoist", "Todoist", "https://ai.todoist.net/mcp", "Add and complete tasks."),
        Mcp("zapier", "Zapier", "https://mcp.zapier.com/api/mcp/mcp", "Run actions across connected apps."),
        Mcp("canva", "Canva", "https://mcp.canva.com/mcp", "Create and edit designs."),
        Mcp("miro", "Miro", "https://mcp.miro.com", "Read and update boards."),
        Mcp("supabase", "Supabase", "https://mcp.supabase.com/mcp", "Manage projects and query databases."),
        Mcp("posthog", "PostHog", "https://mcp.posthog.com/mcp", "Query analytics and feature flags."),
        Mcp("paypal", "PayPal", "https://mcp.paypal.com/mcp", "Manage invoices, orders, and payments."),
        Mcp("attio", "Attio", "https://mcp.attio.com/mcp", "Work with CRM records."),
        Mcp("close", "Close", "https://mcp.close.com/mcp", "Manage leads and sales activity."),
        Mcp("granola", "Granola", "https://mcp.granola.ai/mcp", "Search meeting notes."),
        Mcp("fireflies", "Fireflies", "https://api.fireflies.ai/mcp", "Search meeting transcripts."),
        Mcp("otter", "Otter", "https://mcp.otter.ai/mcp", "Search meeting transcripts."),
        Mcp("calendly", "Calendly", "https://mcp.calendly.com", "Manage scheduling links and events."),
        Mcp("cal", "Cal.com", "https://mcp.cal.com/mcp", "Manage bookings and availability."),
        Mcp("basecamp", "Basecamp", "https://mcp.basecamp.com/mcp", "Manage projects, to-dos, and messages."),
        Mcp("webflow", "Webflow", "https://mcp.webflow.com/mcp", "Work with sites and CMS content."),
        Mcp("wix", "Wix", "https://mcp.wix.com/mcp", "Manage sites and store content."),
        Mcp("jotform", "Jotform", "https://mcp.jotform.com", "Create forms and read submissions."),
        Mcp("klaviyo", "Klaviyo", "https://mcp.klaviyo.com/mcp", "Manage campaigns and audiences."),
        Mcp("ramp", "Ramp", "https://mcp.ramp.com/mcp", "Review spend, cards, and bills."),
        Mcp("mercury", "Mercury", "https://mcp.mercury.com/mcp", "Review accounts and transactions."),
        Mcp("amplitude", "Amplitude", "https://mcp.amplitude.com/mcp", "Query product analytics."),
        Mcp("mixpanel", "Mixpanel", "https://mcp.mixpanel.com/mcp", "Query product analytics."),
        Mcp("neon", "Neon", "https://mcp.neon.tech/mcp", "Manage Postgres projects and queries."),
        Mcp("netlify", "Netlify", "https://netlify-mcp.netlify.app/mcp", "Deploy and manage sites."),
        Mcp("prisma", "Prisma Postgres", "https://mcp.prisma.io/mcp", "Manage Prisma Postgres databases."),
        Mcp("cloudflare-workers", "Cloudflare Workers", "https://bindings.mcp.cloudflare.com/mcp", "Manage Workers, KV, R2, and D1."),
        Mcp("cloudflare-observability", "Cloudflare Observability", "https://observability.mcp.cloudflare.com/mcp", "Read Workers logs and analytics."),
        Mcp("buildkite", "Buildkite", "https://mcp.buildkite.com/mcp", "Inspect pipelines and builds."),
        Mcp("socket", "Socket", "https://mcp.socket.dev", "Review open-source package risks."),
        Mcp("jam", "Jam", "https://mcp.jam.dev/mcp", "Read bug reports and recordings."),
        Mcp("tavily", "Tavily", "https://mcp.tavily.com/mcp", "Search and extract web content."),
        Mcp("apify", "Apify", "https://mcp.apify.com", "Run web scrapers and automations."),
        Mcp("dataforseo", "DataForSEO", "https://mcp.dataforseo.com/v3/mcp", "Query SEO and keyword data."),
        Mcp("semrush", "Semrush", "https://mcp.semrush.com/v1/mcp", "Query SEO and domain analytics."),
        Mcp("ahrefs", "Ahrefs", "https://api.ahrefs.com/mcp/mcp", "Query backlinks and site audits."),
        Mcp("gong", "Gong", "https://mcp.gong.io/mcp", "Search sales calls and transcripts."),
        Mcp("resend", "Resend", "https://mcp.resend.com/mcp", "Send email and manage domains."),
        Mcp("launchdarkly", "LaunchDarkly", "https://mcp.launchdarkly.com/mcp", "Manage feature flags and experiments."),
        Mcp("honeycomb", "Honeycomb", "https://mcp.honeycomb.io/mcp", "Query traces, events, and SLOs."),
        Mcp("digitalocean", "DigitalOcean", "https://mcp.digitalocean.com/mcp", "Manage droplets, apps, and databases."),
        Mcp("inbox-zero", "Inbox Zero", "https://www.getinboxzero.com/mcp", "Manage email rules and inbox cleanup."),
        Mcp("context7", "Context7", "https://mcp.context7.com/mcp", "Find current documentation for code libraries."),
        Mcp("deepwiki", "DeepWiki", "https://mcp.deepwiki.com/mcp", "Ask questions about public repositories."),
        Mcp("exa", "Exa", "https://mcp.exa.ai/mcp", "Search the web."),
        Mcp("firecrawl", "Firecrawl", "https://mcp.firecrawl.dev/mcp", "Search and extract web pages."),
        Mcp("huggingface", "Hugging Face", "https://huggingface.co/mcp", "Search models, datasets, and Spaces."),
        Mcp("microsoft-learn", "Microsoft Learn", "https://learn.microsoft.com/api/mcp", "Search Microsoft documentation."),
        Mcp("aws-knowledge", "AWS Knowledge", "https://knowledge-mcp.global.api.aws", "Search AWS documentation."),
        Mcp("cloudflare-docs", "Cloudflare Docs", "https://docs.mcp.cloudflare.com/mcp", "Search Cloudflare documentation."),
        Mcp("composio", "Composio", "https://connect.composio.dev/mcp", "Use apps through a shared MCP connection."),
        Mcp("treg", "Treg", "https://treg.to/mcp/", "Search and call data APIs."),
        new("everything", "Everything (test server)", "The reference MCP server with sample tools.", Stdio, null, "npx", ["-y", "@modelcontextprotocol/server-everything"]),
    ];

    public static CatalogIntegration? Find(string? id) => All.FirstOrDefault(i => i.Id == id);

    private static CatalogIntegration Mcp(string id, string name, string url, string description) =>
        new(id, name, description, Http, url);
}
