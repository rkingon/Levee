# The examples' architecture

<!-- generated from docs/Examples' build, as dotnet levee diagram draws it, by tests/Levee.Docs.Tests: LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests rewrites it. -->

The app every guide's code comes from, drawn by `dotnet levee diagram` from its build: what the build declares, and
its migrations as compiled. What the build doesn't prove isn't drawn: who the access policy lets call an operation,
which adapter a setting chooses, what a handler writes. `dotnet levee diagram --json` has each of those as unknown,
with why. [The shape of an app](../shape.md#seen-whole) has how to draw your own.

## Modules

Each module's projects, the ports they declare and the adapters implementing them, and the vendors their builds declare.

```mermaid
---
title: "Modules: each one's projects, its ports and their adapters, and the vendors it declares"
---
flowchart LR
  subgraph m0["Examples"]
    a0["Examples.Adapters"]
    a1["Examples.Application"]
    a2["Examples.Client"]
    a3["Examples.Composition"]
    a4["Examples.Contracts"]
    a5["Examples.Domain"]
    a6["Examples.Host"]
    a7["Examples.Kernel"]
    a13["Examples.Projection"]
    a14["Examples.Tool"]
    a15["Examples.Web"]
  end
  subgraph m1["Onboarding"]
    a8["Examples.Onboarding.Adapters"]
    a9["Examples.Onboarding.Application"]
    a10["Examples.Onboarding.Contracts"]
    a11["Examples.Onboarding.Domain"]
    a12["Examples.Onboarding.Host"]
  end
  a16["Levee.Admin.Contracts"]
  a17["Levee.Benchmarks"]
  p0{{"Examples.Application.IAccountRates"}}
  a1 -->|declares port| p0
  a0 -->|implements| p0
  p1{{"Examples.Application.IAcmeChatSocket"}}
  a1 -->|declares port| p1
  a0 -->|implements| p1
  p2{{"Examples.Application.IAcmeDeploys"}}
  a1 -->|declares port| p2
  a0 -->|implements| p2
  p3{{"Examples.Application.IAcmeExports"}}
  a1 -->|declares port| p3
  a0 -->|implements| p3
  p4{{"Examples.Application.IAcmeFeeds"}}
  a1 -->|declares port| p4
  a0 -->|implements| p4
  p5{{"Examples.Application.IBills"}}
  a1 -->|declares port| p5
  a0 -->|implements| p5
  p6{{"Examples.Application.IBuilds"}}
  a1 -->|declares port| p6
  a0 -->|implements| p6
  p7{{"Examples.Application.ICampaigns"}}
  a1 -->|declares port| p7
  a0 -->|implements| p7
  p8{{"Examples.Application.IDevices"}}
  a1 -->|declares port| p8
  a0 -->|implements| p8
  p9{{"Examples.Application.IDigests"}}
  a1 -->|declares port| p9
  a0 -->|implements| p9
  p10{{"Examples.Application.IDomainProofs"}}
  a1 -->|declares port| p10
  a0 -->|implements| p10
  p11{{"Examples.Application.IDrive"}}
  a1 -->|declares port| p11
  a0 -->|implements| p11
  p12{{"Examples.Application.IDriveConnections"}}
  a1 -->|declares port| p12
  a0 -->|implements| p12
  p13{{"Examples.Application.IEstimates"}}
  a1 -->|declares port| p13
  a0 -->|implements| p13
  p14{{"Examples.Application.IInbox"}}
  a1 -->|declares port| p14
  a0 -->|implements| p14
  p15{{"Examples.Application.IKeywordRoutes"}}
  a1 -->|declares port| p15
  a0 -->|implements| p15
  p16{{"Examples.Application.ILedgers"}}
  a1 -->|declares port| p16
  a0 -->|implements| p16
  p17{{"Examples.Application.IMailer"}}
  a1 -->|declares port| p17
  a0 -->|implements as acme| p17
  a0 -->|implements as outbox| p17
  p18{{"Examples.Application.INoteCounts"}}
  a1 -->|declares port| p18
  a0 -->|implements| p18
  p19{{"Examples.Application.INoteFeed"}}
  a1 -->|declares port| p19
  a0 -->|implements| p19
  p20{{"Examples.Application.INoteViews"}}
  a1 -->|declares port| p20
  a0 -->|implements| p20
  p21{{"Examples.Application.INotes"}}
  a1 -->|declares port| p21
  a0 -->|implements| p21
  p22{{"Examples.Application.IOperatorAccounts"}}
  a1 -->|declares port| p22
  a0 -->|implements| p22
  p23{{"Examples.Application.IOrganizationProfiles"}}
  a1 -->|declares port| p23
  a0 -->|implements| p23
  p24{{"Examples.Application.IPayments"}}
  a1 -->|declares port| p24
  a0 -->|implements as acme| p24
  p25{{"Examples.Application.IReceiptPrinter"}}
  a1 -->|declares port| p25
  a0 -->|implements| p25
  p26{{"Examples.Application.IReminderChannels"}}
  a1 -->|declares port| p26
  a0 -->|implements as sandbox| p26
  p27{{"Examples.Application.IReminders"}}
  a1 -->|declares port| p27
  a0 -->|implements| p27
  p28{{"Examples.Application.IReplies"}}
  a1 -->|declares port| p28
  a0 -->|implements| p28
  p29{{"Examples.Application.IRestoreAttempts"}}
  a1 -->|declares port| p29
  a0 -->|implements| p29
  p30{{"Examples.Application.ISentMessages"}}
  a1 -->|declares port| p30
  a0 -->|implements| p30
  p31{{"Examples.Application.IShippingRates"}}
  a1 -->|declares port| p31
  a0 -->|implements as acme| p31
  a0 -->|implements as embedded| p31
  a0 -->|implements as fixed| p31
  p32{{"Examples.Application.ISignOnDomains"}}
  a1 -->|declares port| p32
  a0 -->|implements| p32
  p33{{"Examples.Application.ISignOnProviders"}}
  a1 -->|declares port| p33
  a0 -->|implements| p33
  p34{{"Examples.Application.ISubscriptions"}}
  a1 -->|declares port| p34
  a0 -->|implements| p34
  p35{{"Examples.Application.ITeams"}}
  a1 -->|declares port| p35
  a0 -->|implements| p35
  p36{{"Examples.Application.ITenantConnections"}}
  a1 -->|declares port| p36
  a0 -->|implements| p36
  p37{{"Examples.Application.ITenantNames"}}
  a1 -->|declares port| p37
  a0 -->|implements| p37
  p38{{"Examples.Application.ITenantSignOns"}}
  a1 -->|declares port| p38
  a0 -->|implements| p38
  p39{{"Examples.Application.ITenantStanding"}}
  a1 -->|declares port| p39
  a0 -->|implements| p39
  p40{{"Examples.Application.ITenantWebhooks"}}
  a1 -->|declares port| p40
  a0 -->|implements| p40
  p41{{"Examples.Application.ITenants"}}
  a1 -->|declares port| p41
  a0 -->|implements| p41
  p42{{"Examples.Application.ITexter"}}
  a1 -->|declares port| p42
  a0 -->|implements| p42
  p43{{"Examples.Application.IWebhookDeliveries"}}
  a1 -->|declares port| p43
  a0 -->|implements| p43
  p44{{"Examples.Onboarding.Application.IChecklists"}}
  a9 -->|declares port| p44
  a8 -->|implements| p44
  v0[/"acme"/]
  v1[/"acme_auth"/]
  v2[/"acme_chat"/]
  v3[/"acme_drive"/]
  v4[/"acme_ledger"/]
  v5[/"acme_lookups"/]
  v6[/"acme_mail"/]
  v7[/"acme_parts"/]
  v8[/"acme_pay"/]
  v9[/"acme_post"/]
  v10[/"acme_quotes"/]
  v11[/"acme_reports"/]
  v12[/"acme_tenant_ledger"/]
  v13[/"acme_texts"/]
  v14[/"aws_s3"/]
  v15[/"tenant_webhooks"/]
  a0 -->|declares provider| v0
  a0 -->|declares provider| v1
  a0 -->|declares provider| v2
  a0 -->|declares provider| v3
  a0 -->|declares provider| v4
  a0 -->|declares provider| v5
  a0 -->|declares provider| v6
  a0 -->|declares provider| v7
  a0 -->|declares provider| v8
  a0 -->|declares provider| v9
  a0 -->|declares provider| v10
  a0 -->|declares provider| v11
  a0 -->|declares provider| v12
  a0 -->|declares provider| v13
  a0 -->|declares provider| v14
  a0 -->|declares provider| v15
  m0 -->|references| m1
  a0 -.->|maps its model| m1
  classDef solution stroke-dasharray: 4 4
  class a2,a14,a15,a17 solution
```

## Roles

Each project in its role, each arrow a reference: the shape [the roles](roles.md) hold every build to.

```mermaid
---
title: "Roles: each project in its role, each arrow a reference"
---
flowchart LR
  subgraph role_0["Host"]
    a6["Examples.Host"]
  end
  subgraph role_1["HostPart"]
    a12["Examples.Onboarding.Host"]
  end
  subgraph role_2["Composition"]
    a3["Examples.Composition"]
  end
  subgraph role_3["Projection"]
    a13["Examples.Projection"]
  end
  subgraph role_4["Application"]
    a1["Examples.Application"]
    a9["Examples.Onboarding.Application"]
  end
  subgraph role_5["Adapter"]
    a0["Examples.Adapters"]
    a8["Examples.Onboarding.Adapters"]
  end
  subgraph role_7["Domain"]
    a5["Examples.Domain"]
    a11["Examples.Onboarding.Domain"]
  end
  subgraph role_8["Contracts"]
    a4["Examples.Contracts"]
    a10["Examples.Onboarding.Contracts"]
    a16["Levee.Admin.Contracts"]
  end
  subgraph role_9["Kernel"]
    a7["Examples.Kernel"]
  end
  subgraph role_10["Client"]
    a2["Examples.Client"]
  end
  subgraph role_11["Web"]
    a15["Examples.Web"]
  end
  subgraph role_12["Tool"]
    a14["Examples.Tool"]
    a17["Levee.Benchmarks"]
  end
  a0 --> a1
  a0 --> a4
  a0 --> a5
  a0 --> a7
  a0 --> a8
  a1 --> a4
  a1 --> a5
  a1 --> a7
  a2 --> a4
  a3 --> a0
  a3 --> a1
  a3 --> a4
  a3 --> a5
  a3 --> a8
  a3 --> a9
  a3 --> a10
  a3 --> a13
  a3 --> a16
  a4 --> a7
  a5 --> a7
  a6 --> a3
  a6 --> a4
  a6 --> a12
  a6 --> a13
  a8 --> a9
  a8 --> a11
  a9 --> a10
  a9 --> a11
  a12 --> a10
  a13 --> a4
  a14 --> a3
  a15 --> a4
  classDef solution stroke-dasharray: 4 4
  class a2,a14,a15,a17 solution
```

## Operations

What the Host serves, by the assembly declaring each, and the clients whose projects reference them.

```mermaid
---
title: "Operations: what the Host serves, by the assembly declaring each, and the clients referencing them"
---
flowchart LR
  subgraph a1["Examples.Application"]
    o133["sso.route<br/>sso · read · unscoped"]
  end
  subgraph a4["Examples.Contracts"]
    o0["acme.check<br/>member · read · input"]
    o1["acme.connect<br/>member · write · input"]
    o2["acme.event<br/>acme-events · write · caller"]
    o3["acme.feed<br/>acme-events · read · caller"]
    o4["acme.ledger_balance<br/>member · read · input"]
    o5["acme.message_status<br/>acme-events · write · caller"]
    o6["acme.message_statuses<br/>acme-events · read · caller"]
    o7["acme.payment<br/>acme-payments · write · input"]
    o8["acme.rate<br/>member · read · input"]
    o9["acme.webhook_key<br/>member · write · input"]
    o10["bills.issue<br/>member · write · input"]
    o11["bills.issue_due<br/>member · write · input"]
    o12["campaigns.estimate<br/>member · read · input"]
    o13["campaigns.publish_estimate<br/>member · write · input"]
    o14["campaigns.queue_stale_estimates<br/>system · write · platform"]
    o15["campaigns.read<br/>member · read · input"]
    o16["campaigns.revise<br/>member · write · input"]
    o17["campaigns.start_backfill<br/>system · write · platform"]
    o18["clients.hand_over<br/>member · write · input"]
    o19["clients.list<br/>member · read · input"]
    o20["clients.register<br/>member · write · input"]
    o21["clients.register_vaulted<br/>member · write · input"]
    o22["clients.revoke<br/>member · write · input"]
    o23["consents.mine<br/>person · read · unscoped"]
    o24["consents.revoke<br/>person · write · unscoped"]
    o25["content.published<br/>system · write · platform"]
    o26["devices.find<br/>member · read · input"]
    o27["digests.mail<br/>member · external · input"]
    o28["digests.record<br/>member · write · input"]
    o29["digests.record_review_failed<br/>member · write · input"]
    o30["digests.rerun<br/>member · write · input"]
    o31["digests.review_year<br/>member · write · input"]
    o32["digests.sent<br/>member · read · input"]
    o33["digests.start_nightly<br/>system · write · platform"]
    o34["drive.connect<br/>member · write · input"]
    o35["drive.consent<br/>member · write|external · input"]
    o36["drive.disconnect<br/>member · write · input"]
    o37["drive.files<br/>member · read · input"]
    o38["hooks.deliver<br/>webhooks · external · input"]
    o39["hooks.deliveries<br/>member · read · input"]
    o40["hooks.list<br/>member · read · input"]
    o41["hooks.replay<br/>member · write · input"]
    o42["hooks.rotate<br/>member · write · input"]
    o43["hooks.subscribe<br/>member · write · input"]
    o44["hooks.turn_on<br/>member · write · input"]
    o45["hooks.unsubscribe<br/>member · write · input"]
    o46["identity.verify<br/>member · write · input"]
    o47["invitations.accept<br/>person · write · input"]
    o48["invitations.decline<br/>person · write · unscoped"]
    o49["invitations.list<br/>owner · read · input"]
    o50["invitations.mine<br/>person · read · unscoped"]
    o51["invitations.revoke<br/>owner · write · input"]
    o52["invitations.send<br/>invitations · external · unscoped"]
    o53["invitations.send_to_organization<br/>invitations · external · unscoped"]
    o54["keys.issue<br/>member · write · input"]
    o55["keys.issue_agent<br/>member · write · input"]
    o56["keys.list<br/>member · read · input"]
    o57["keys.revoke<br/>member · write · input"]
    o82["members.grant<br/>owner · write · input"]
    o83["members.invite<br/>owner · write · input"]
    o84["members.mine<br/>member · read · unscoped"]
    o85["notes.call_off_reminder<br/>member · write · input"]
    o86["notes.count<br/>member · read · input"]
    o87["notes.create<br/>member · write · input"]
    o88["notes.export_csv<br/>member · read · input"]
    o89["notes.get<br/>member · read · input"]
    o90["notes.import<br/>member · write · input"]
    o91["notes.list<br/>member · read · input"]
    o92["notes.notify_followers<br/>member · write|external · input"]
    o93["notes.now<br/>member · read · input"]
    o94["notes.post<br/>member · write · input"]
    o95["notes.record_reminder_failed<br/>member · write · input"]
    o96["notes.remind_followers<br/>member · write|external · input"]
    o97["notes.restore<br/>member · write · input"]
    o98["notes.restore_attempted<br/>system · write · input"]
    o99["notes.schedule_reminder<br/>member · write · input"]
    o100["notes.since<br/>member · read · input"]
    o101["notes.summary<br/>member · read · input"]
    o104["orders.print_receipt<br/>member · write|external · input"]
    o105["organizations.accept<br/>person · write · parent"]
    o106["organizations.admin_invite<br/>platform-admin · write · platform"]
    o107["organizations.admin_members<br/>platform-admin · read · platform"]
    o108["organizations.close<br/>platform-admin · write · platform"]
    o109["organizations.create<br/>system · write · platform"]
    o110["organizations.grant<br/>owner · write · parent"]
    o111["organizations.members<br/>member · read · parent"]
    o112["organizations.register_client<br/>owner · write · parent"]
    o113["organizations.rename<br/>owner · write · parent"]
    o114["players.get<br/>anyone · read · unscoped"]
    o115["profile.contact<br/>person · read · unscoped"]
    o116["quotes.billed<br/>member · read · input"]
    o117["short_code.receive<br/>system · write · input"]
    o118["short_code.route<br/>system · read · platform"]
    o119["sign_in.admit_client<br/>sign-in · read · input"]
    o120["sign_in.admit_organization_client<br/>sign-in · read · parent"]
    o121["sign_in.decide<br/>sign-in · read · unscoped"]
    o122["sign_in.keep_guest_work<br/>sign-in · write · input"]
    o123["sign_in.send_email_code<br/>sign-in · external · unscoped"]
    o124["sign_in.send_text_code<br/>sign-in · external · unscoped"]
    o125["sign_in.signed_out<br/>sign-in · write · unscoped"]
    o126["sign_on.claim_domain<br/>owner · write · input"]
    o127["sign_on.configure<br/>owner · write · input"]
    o128["sign_on.member<br/>sign-in · write · input"]
    o129["sign_on.provider<br/>sign-in · read · input"]
    o130["sign_on.route<br/>sign-in · read · platform"]
    o131["sign_on.verify_domain<br/>owner · write · input"]
    o132["sign_on.vouches<br/>sign-in · read · input"]
    o134["staff.grant<br/>platform-admin · write · platform"]
    o135["staff.grant_domain<br/>platform-admin · write · platform"]
    o136["subscriptions.charge<br/>system · write|external · caller"]
    o137["subscriptions.renew<br/>member · write · input"]
    o138["suppressions.holder<br/>platform-admin · read · platform"]
    o139["teams.history<br/>member · read · input"]
    o140["teams.publish_roster<br/>member · write · input"]
    o141["teams.rename<br/>member · write · input"]
    o142["tenants.found<br/>person · write · input"]
    o143["tenants.list<br/>platform-admin · read · platform"]
    o144["tenants.name<br/>sign-in · read · input"]
    o145["tenants.plan<br/>member · read · input"]
    o146["tenants.set_flag<br/>platform-admin · write · platform"]
    o147["tenants.set_plan<br/>platform-admin · write · platform"]
    o148["tenants.set_retention<br/>platform-admin · write · platform"]
    o149["texts.deliveries<br/>platform-admin · read · platform"]
    o150["texts.receive<br/>webhook · write · input"]
    o151["texts.replay<br/>platform-admin · write · platform"]
    o152["texts.route<br/>webhook · read · parent"]
    o153["trials.offer<br/>anyone · read · unscoped"]
    o154["waitlist.join<br/>anyone · write · unscoped"]
    o155["webhooks.point<br/>member · write · input"]
    o156["webhooks.send<br/>member · write|external · input"]
    s157(["notes.follow<br/>member · streams Examples.Contracts.NoteView · input"])
    s158(["notes.watch<br/>member · streams Examples.Contracts.NoteView · input"])
  end
  subgraph a10["Examples.Onboarding.Contracts"]
    o102["onboarding.checklist<br/>member · read · input"]
    o103["onboarding.start<br/>member · write · input"]
  end
  subgraph a16["Levee.Admin.Contracts"]
    o58["levee.clients.issue<br/>levee.credentials.write · write · platform"]
    o59["levee.clients.list<br/>levee.credentials.read · read · platform"]
    o60["levee.clients.revoke<br/>levee.credentials.write · write · platform"]
    o61["levee.credentials.cancel<br/>levee.credentials.write · write · platform"]
    o62["levee.credentials.pending<br/>levee.credentials.read · read · platform"]
    o63["levee.credentials.redeem<br/>levee.credentials.write · write · platform"]
    o64["levee.events.drains<br/>levee.events.read · read · platform"]
    o65["levee.events.rejected<br/>levee.events.read · read · platform"]
    o66["levee.events.replay<br/>levee.events.write · write · platform"]
    o67["levee.inbound.list<br/>levee.deliveries.read · read · platform"]
    o68["levee.inbound.replay<br/>levee.deliveries.write · write · platform"]
    o69["levee.invitations.invite<br/>levee.directory.write · write · platform"]
    o70["levee.invitations.list<br/>levee.directory.read · read · platform"]
    o71["levee.invitations.revoke<br/>levee.directory.write · write · platform"]
    o72["levee.keys.issue<br/>levee.credentials.write · write · platform"]
    o73["levee.keys.list<br/>levee.credentials.read · read · platform"]
    o74["levee.keys.revoke<br/>levee.credentials.write · write · platform"]
    o75["levee.members.grant<br/>levee.directory.write · write · platform"]
    o76["levee.members.list<br/>levee.directory.read · read · platform"]
    o77["levee.members.revoke<br/>levee.directory.write · write · platform"]
    o78["levee.orgs.found<br/>levee.directory.write · write · platform"]
    o79["levee.orgs.list<br/>levee.directory.read · read · platform"]
    o80["levee.webhooks.list<br/>levee.deliveries.read · read · platform"]
    o81["levee.webhooks.replay<br/>levee.deliveries.write · write · platform"]
  end
  a2["Examples.Client<br/>Client"]
  a2 -->|references| a4
  a15["Examples.Web<br/>Web"]
  a15 -->|references| a4
  %% Who may call each: the access policy decides at run time, so it isn't drawn.
```

## Data

Each table the migrations make and the isolation they install, a dashed one where it isn't proved; each child to its root.

```mermaid
---
title: "Data: each table its migrations make, the isolation they install, and the root each child is held to"
---
flowchart LR
  subgraph c0["Examples.Adapters.AppDbContext · Examples.Adapters"]
    t0[("bills<br/>scope(Tenant)")]
    t1[("campaign_estimates<br/>scope(tenant) · append-only")]
    t2[("campaigns<br/>scope(Tenant)")]
    t3[("digests<br/>scope(tenant)")]
    t4[("drive_connections<br/>isolation unknown")]
    t5[("notes<br/>scope(Tenant) · feed")]
    t6[("onboarding_checklists<br/>scope(Tenant)")]
    t7[("operators<br/>shared")]
    t8[("platform_accounts<br/>shared")]
    t9[("reminders<br/>scope(Tenant)")]
    t10[("restore_attempts<br/>scope(Tenant)")]
    t11[("sent_messages<br/>scope(Tenant)")]
    t12[("sign_on_domains<br/>scope(Tenant)")]
    t13[("sign_on_providers<br/>scope(Tenant)")]
    t14[("subscriptions<br/>scope(Tenant)")]
    t15[("team_members<br/>scope(tenant)")]
    t16[("teams<br/>scope(tenant)")]
    t17[("tenant_connections<br/>scope(Tenant)")]
    t18[("tenant_webhooks<br/>scope(Tenant)")]
    t19[("text_lines<br/>parent(Organization)")]
  end
  t15 -->|child of, by team_id| t16
  classDef unknown stroke-dasharray: 4 4
  class t4 unknown
```

## Containers

What runs, the database its migrations make, and each vendor it declares, as C4.

```mermaid
C4Container
  title "Examples.Host"
  Container(a6, "Examples.Host", "Host", "157 operations, 2 subscriptions")
  Container(a14, "Examples.Tool", "Tool", "run as the database's owner")
  Container(a17, "Levee.Benchmarks", "Tool", "run as the database's owner")
  Container(a15, "Examples.Web", "Web", "")
  ContainerDb(db, "PostgreSQL", "", "20 tables its migrations make")
  System_Ext(v0, "acme", "a vendor")
  System_Ext(v1, "acme_auth", "a vendor")
  System_Ext(v2, "acme_chat", "a vendor")
  System_Ext(v3, "acme_drive", "a vendor")
  System_Ext(v4, "acme_ledger", "a vendor")
  System_Ext(v5, "acme_lookups", "a vendor")
  System_Ext(v6, "acme_mail", "a vendor")
  System_Ext(v7, "acme_parts", "a vendor")
  System_Ext(v8, "acme_pay", "a vendor")
  System_Ext(v9, "acme_post", "a vendor")
  System_Ext(v10, "acme_quotes", "a vendor")
  System_Ext(v11, "acme_reports", "a vendor")
  System_Ext(v12, "acme_tenant_ledger", "a vendor")
  System_Ext(v13, "acme_texts", "a vendor")
  System_Ext(v14, "aws_s3", "a vendor")
  System_Ext(v15, "tenant_webhooks", "a vendor")
  Rel(a6, db, "migrations in Examples.Adapters")
  Rel(a15, a6, "references Examples.Contracts")
  Rel(a6, v0, "declares provider")
  Rel(a6, v1, "declares provider")
  Rel(a6, v2, "declares provider")
  Rel(a6, v3, "declares provider")
  Rel(a6, v4, "declares provider")
  Rel(a6, v5, "declares provider")
  Rel(a6, v6, "declares provider")
  Rel(a6, v7, "declares provider")
  Rel(a6, v8, "declares provider")
  Rel(a6, v9, "declares provider")
  Rel(a6, v10, "declares provider")
  Rel(a6, v11, "declares provider")
  Rel(a6, v12, "declares provider")
  Rel(a6, v13, "declares provider")
  Rel(a6, v14, "declares provider")
  Rel(a6, v15, "declares provider")
```
