---
title: Merconiq Documentation
description: Run, integrate and extend Merconiq, an open-source .NET platform for inventory, procurement and evolving ERP workflows.
landing: true
---
<section class="hero" aria-labelledby="hero-title">
  <div class="hero-copy">
    <p class="eyebrow"><span></span> OPEN SOURCE · SELF-HOSTED</p>
    <h1 id="hero-title">Build anything.<br>Manage everything.<br><em>Powered by .NET.</em></h1>
    <p>Merconiq is building a .NET alternative to Frappe and ERPNext: a metadata-driven framework and an ERP application powered by it. Explore the working app, the framework direction, and the evidence behind both.</p>
    <div class="hero-actions"><a class="primary" href="{{ '/QUICKSTART.html' | relative_url }}">Get started <span aria-hidden="true">→</span></a><a class="secondary" href="{{ '/API.html' | relative_url }}">Browse the API</a></div>
  </div>
  <div class="hero-map">
    <p class="eyebrow">ONE STACK · TWO PRODUCTS</p>
    <div><b>01</b><span>Merconiq Framework<small>Metadata-driven apps · target</small></span></div>
    <div><b>02</b><span>Merconiq ERP<small>Typed business workflows · evolving</small></span></div>
    <div><b>03</b><span>.NET 11 + PostgreSQL<small>Shared, self-hosted foundation</small></span></div>
  </div>
</section>
<section class="quick-panel" aria-labelledby="docker-title">
  <div><p class="eyebrow">LOCAL DEVELOPMENT</p><h2 id="docker-title">Start with Docker</h2><p>Clone the source first. The Quickstart covers required secrets, migrations and first-admin setup.</p><a href="{{ '/QUICKSTART.html' | relative_url }}">Open the full Quickstart →</a></div>
  <div>
{% highlight bash %}
git clone https://github.com/nirzaf/merconiq.git
cd merconiq
cp .env.example .env
# Configure secrets, then follow the Quickstart.
{% endhighlight %}
  </div>
</section>
<section class="doc-start" aria-labelledby="start-title">
  <p class="eyebrow">CHOOSE YOUR PATH</p>
  <h2 id="start-title">Start with what you need</h2>
  <div class="cards">
    <a href="{{ '/FRAMEWORK.html' | relative_url }}"><span>FRAMEWORK</span><strong>Build applications</strong><p>See the hybrid design for custom fields, forms, workflows and extensions.</p><b aria-hidden="true">↗</b></a>
    <a href="{{ '/ERP.html' | relative_url }}"><span>ERP</span><strong>Explore modules</strong><p>See the working business capabilities and what still needs implementation or verification.</p><b aria-hidden="true">↗</b></a>
    <a href="{{ '/DEVELOPERS.html' | relative_url }}"><span>DEVELOPERS</span><strong>Extend the codebase</strong><p>Get the pinned toolchain, local test commands and supported extension boundaries.</p><b aria-hidden="true">↗</b></a>
    <a href="{{ '/PARITY_DASHBOARD.html' | relative_url }}"><span>PARITY</span><strong>Check the evidence</strong><p>Separate verified behaviors from partial, implemented and planned scope.</p><b aria-hidden="true">↗</b></a>
    <a href="{{ '/QUICKSTART.html' | relative_url }}"><span>01 · SETUP</span><strong>Run it locally</strong><p>Start the development stack with Docker Compose and open the app and Swagger.</p><b aria-hidden="true">↗</b></a>
    <a href="{{ '/USER_GUIDE.html' | relative_url }}"><span>02 · OPERATIONS</span><strong>Use the app</strong><p>Find the guides for importing items, managing stock and working with purchase orders.</p><b aria-hidden="true">↗</b></a>
    <a href="{{ '/API.html' | relative_url }}"><span>03 · INTEGRATION</span><strong>Build an integration</strong><p>Explore the versioned API, authentication requirements and webhook contracts.</p><b aria-hidden="true">↗</b></a>
    <a href="{{ '/BACKUP_RESTORE.html' | relative_url }}"><span>04 · RECOVERY</span><strong>Plan for recovery</strong><p>Find backup, isolated restore and post-restore verification procedures.</p><b aria-hidden="true">↗</b></a>
  </div>
</section>
<section class="modules" aria-labelledby="modules-title">
  <p class="eyebrow">ERP MODULES</p><h2 id="modules-title">Explore the business domains</h2>
  <p>These are current entry points and bounded backend capabilities, not a claim of full upstream parity.</p>
  <div class="module-grid">
    <a href="{{ '/INVENTORY_VALUATION.html' | relative_url }}"><strong>Inventory</strong><small>Stock movements, costing and transit</small></a>
    <a href="{{ '/FINANCE_POSTING.html' | relative_url }}"><strong>Finance</strong><small>Posting, fiscal controls and reconciliation</small></a>
    <a href="{{ '/API.html' | relative_url }}#point-of-sale-apis"><strong>POS</strong><small>Registers, sales and refunds API</small></a>
    <a href="{{ '/API.html' | relative_url }}#finance-reconciliation-and-operations-endpoints"><strong>CRM</strong><small>Company-scoped leads and pipeline</small></a>
    <a href="{{ '/API.html' | relative_url }}#hr-payroll-and-manufacturing"><strong>HR / Payroll</strong><small>Employee, leave and pay-run APIs</small></a>
    <a href="{{ '/API.html' | relative_url }}#hr-payroll-and-manufacturing"><strong>Manufacturing</strong><small>BOMs, work orders and materials</small></a>
    <a href="{{ '/FORECASTING.html' | relative_url }}"><strong>Forecasting</strong><small>On-host managed and SSA models</small></a>
  </div>
</section>
<section class="status-panel" aria-labelledby="status-title">
  <div><p class="eyebrow">PROJECT STATUS</p><h2 id="status-title">What’s verified today?</h2><p>Inventory and procurement are the foundation. ERPNext parity is a goal, not a completed certification. Cash-flow reconciliation is tested; the classified statement and its browser workflow are not yet verified.</p></div>
  <a href="{{ '/PARITY_DASHBOARD.html' | relative_url }}">View the parity dashboard <span aria-hidden="true">→</span></a>
</section>
