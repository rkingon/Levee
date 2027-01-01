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
  p5{{"Examples.Application.IAgentDrive"}}
  a1 -->|declares port| p5
  a0 -->|implements| p5
  p6{{"Examples.Application.IAgentDriveConnections"}}
  a1 -->|declares port| p6
  a0 -->|implements| p6
  p7{{"Examples.Application.IAssistant"}}
  a1 -->|declares port| p7
  a0 -->|implements| p7
  p8{{"Examples.Application.IBills"}}
  a1 -->|declares port| p8
  a0 -->|implements| p8
  p9{{"Examples.Application.IBuilds"}}
  a1 -->|declares port| p9
  a0 -->|implements| p9
  p10{{"Examples.Application.ICampaigns"}}
  a1 -->|declares port| p10
  a0 -->|implements| p10
  p11{{"Examples.Application.ICodeVerifier"}}
  a1 -->|declares port| p11
  a0 -->|implements| p11
  p12{{"Examples.Application.ICustomerSearch"}}
  a1 -->|declares port| p12
  a0 -->|implements| p12
  p13{{"Examples.Application.IDevices"}}
  a1 -->|declares port| p13
  a0 -->|implements| p13
  p14{{"Examples.Application.IDigests"}}
  a1 -->|declares port| p14
  a0 -->|implements| p14
  p15{{"Examples.Application.IDomainProofs"}}
  a1 -->|declares port| p15
  a0 -->|implements| p15
  p16{{"Examples.Application.IDrive"}}
  a1 -->|declares port| p16
  a0 -->|implements| p16
  p17{{"Examples.Application.IDriveConnections"}}
  a1 -->|declares port| p17
  a0 -->|implements| p17
  p18{{"Examples.Application.IEstimates"}}
  a1 -->|declares port| p18
  a0 -->|implements| p18
  p19{{"Examples.Application.IInbox"}}
  a1 -->|declares port| p19
  a0 -->|implements| p19
  p20{{"Examples.Application.IInvoicing"}}
  a1 -->|declares port| p20
  a0 -->|implements| p20
  p21{{"Examples.Application.IKeywordRoutes"}}
  a1 -->|declares port| p21
  a0 -->|implements| p21
  p22{{"Examples.Application.ILedgers"}}
  a1 -->|declares port| p22
  a0 -->|implements| p22
  p23{{"Examples.Application.IMailer"}}
  a1 -->|declares port| p23
  a0 -->|implements as acme| p23
  a0 -->|implements as outbox| p23
  p24{{"Examples.Application.INoteCounts"}}
  a1 -->|declares port| p24
  a0 -->|implements| p24
  p25{{"Examples.Application.INoteFeed"}}
  a1 -->|declares port| p25
  a0 -->|implements| p25
  p26{{"Examples.Application.INoteViews"}}
  a1 -->|declares port| p26
  a0 -->|implements| p26
  p27{{"Examples.Application.INotes"}}
  a1 -->|declares port| p27
  a0 -->|implements| p27
  p28{{"Examples.Application.INumbers"}}
  a1 -->|declares port| p28
  a0 -->|implements| p28
  p29{{"Examples.Application.IOperatorAccounts"}}
  a1 -->|declares port| p29
  a0 -->|implements| p29
  p30{{"Examples.Application.IOrganizationDirectory"}}
  a1 -->|declares port| p30
  a0 -->|implements| p30
  p31{{"Examples.Application.IOrganizationProfiles"}}
  a1 -->|declares port| p31
  a0 -->|implements| p31
  p32{{"Examples.Application.IPayments"}}
  a1 -->|declares port| p32
  a0 -->|implements as acme| p32
  p33{{"Examples.Application.IReceiptPrinter"}}
  a1 -->|declares port| p33
  a0 -->|implements| p33
  p34{{"Examples.Application.IReminderChannels"}}
  a1 -->|declares port| p34
  a0 -->|implements as sandbox| p34
  p35{{"Examples.Application.IReminders"}}
  a1 -->|declares port| p35
  a0 -->|implements| p35
  p36{{"Examples.Application.IReplies"}}
  a1 -->|declares port| p36
  a0 -->|implements| p36
  p37{{"Examples.Application.IRestoreAttempts"}}
  a1 -->|declares port| p37
  a0 -->|implements| p37
  p38{{"Examples.Application.ISentMessages"}}
  a1 -->|declares port| p38
  a0 -->|implements| p38
  p39{{"Examples.Application.IShippingRates"}}
  a1 -->|declares port| p39
  a0 -->|implements as acme| p39
  a0 -->|implements as embedded| p39
  a0 -->|implements as fixed| p39
  p40{{"Examples.Application.ISignOnDomains"}}
  a1 -->|declares port| p40
  a0 -->|implements| p40
  p41{{"Examples.Application.ISignOnProviders"}}
  a1 -->|declares port| p41
  a0 -->|implements| p41
  p42{{"Examples.Application.ISubscriptions"}}
  a1 -->|declares port| p42
  a0 -->|implements| p42
  p43{{"Examples.Application.ITeams"}}
  a1 -->|declares port| p43
  a0 -->|implements| p43
  p44{{"Examples.Application.ITenantConnections"}}
  a1 -->|declares port| p44
  a0 -->|implements| p44
  p45{{"Examples.Application.ITenantNames"}}
  a1 -->|declares port| p45
  a0 -->|implements| p45
  p46{{"Examples.Application.ITenantSignOns"}}
  a1 -->|declares port| p46
  a0 -->|implements| p46
  p47{{"Examples.Application.ITenantStanding"}}
  a1 -->|declares port| p47
  a0 -->|implements| p47
  p48{{"Examples.Application.ITenantWebhooks"}}
  a1 -->|declares port| p48
  a0 -->|implements| p48
  p49{{"Examples.Application.ITenants"}}
  a1 -->|declares port| p49
  a0 -->|implements| p49
  p50{{"Examples.Application.ITexter"}}
  a1 -->|declares port| p50
  a0 -->|implements| p50
  p51{{"Examples.Application.IWebhookDeliveries"}}
  a1 -->|declares port| p51
  a0 -->|implements| p51
  p52{{"Examples.Onboarding.Application.IChecklists"}}
  a9 -->|declares port| p52
  a8 -->|implements| p52
  v0[/"acme"/]
  v1[/"acme_agent_drive"/]
  v2[/"acme_auth"/]
  v3[/"acme_chat"/]
  v4[/"acme_docs"/]
  v5[/"acme_drive"/]
  v6[/"acme_ledger"/]
  v7[/"acme_lookups"/]
  v8[/"acme_mail"/]
  v9[/"acme_parts"/]
  v10[/"acme_pay"/]
  v11[/"acme_post"/]
  v12[/"acme_quotes"/]
  v13[/"acme_reports"/]
  v14[/"acme_tenant_ledger"/]
  v15[/"acme_texts"/]
  v16[/"acme_verify"/]
  v17[/"avm"/]
  v18[/"aws_s3"/]
  v19[/"aws_ses"/]
  v20[/"billing"/]
  v21[/"tenant_webhooks"/]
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
  a0 -->|declares provider| v16
  a0 -->|declares provider| v17
  a0 -->|declares provider| v18
  a0 -->|declares provider| v19
  a0 -->|declares provider| v20
  a0 -->|declares provider| v21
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
    o148["sso.route<br/>sso · read · unscoped"]
  end
  subgraph a4["Examples.Contracts"]
    o0["access.mine<br/>member · read · input"]
    o1["accounts.open<br/>account · write · input"]
    o2["acme.check<br/>member · read · input"]
    o3["acme.connect<br/>member · write · input"]
    o4["acme.event<br/>acme-events · write · caller"]
    o5["acme.feed<br/>acme-events · read · caller"]
    o6["acme.ledger_balance<br/>member · read · input"]
    o7["acme.message_status<br/>acme-events · write · caller"]
    o8["acme.message_statuses<br/>acme-events · read · caller"]
    o9["acme.payment<br/>acme-payments · write · input"]
    o10["acme.rate<br/>member · read · input"]
    o11["acme.webhook_key<br/>member · write · input"]
    o12["agents.drive_connect<br/>owner · write · input"]
    o13["agents.drive_consent<br/>owner · write|external · input"]
    o14["assistant.usage<br/>member · read · input"]
    o15["bills.issue<br/>member · write · input"]
    o16["bills.issue_due<br/>member · write · input"]
    o17["campaigns.estimate<br/>member · read · input"]
    o18["campaigns.publish_estimate<br/>member · write · input"]
    o19["campaigns.queue_stale_estimates<br/>system · write · platform"]
    o20["campaigns.read<br/>member · read · input"]
    o21["campaigns.revise<br/>member · write · input"]
    o22["campaigns.start_backfill<br/>system · write · platform"]
    o23["clients.change_access<br/>member · write · input"]
    o24["clients.hand_over<br/>member · write · input"]
    o25["clients.list<br/>member · read · input"]
    o26["clients.register<br/>member · write · input"]
    o27["clients.register_vaulted<br/>member · write · input"]
    o28["clients.revoke<br/>member · write · input"]
    o29["consents.mine<br/>person · read · unscoped"]
    o30["consents.revoke<br/>person · write · unscoped"]
    o31["content.published<br/>system · write · platform"]
    o32["customers.find<br/>member · read · input"]
    o33["devices.find<br/>member · read · input"]
    o34["digests.mail<br/>member · external · input"]
    o35["digests.record<br/>member · write · input"]
    o36["digests.record_review_failed<br/>member · write · input"]
    o37["digests.rerun<br/>member · write · input"]
    o38["digests.review_year<br/>member · write · input"]
    o39["digests.sent<br/>member · read · input"]
    o40["digests.start_nightly<br/>system · write · platform"]
    o41["drive.connect<br/>member · write · input"]
    o42["drive.consent<br/>member · write|external · input"]
    o43["drive.disconnect<br/>member · write · input"]
    o44["drive.files<br/>member · read · input"]
    o45["hooks.deliver<br/>webhooks · external · input"]
    o46["hooks.deliveries<br/>member · read · input"]
    o47["hooks.list<br/>member · read · input"]
    o48["hooks.replay<br/>member · write · input"]
    o49["hooks.rotate<br/>member · write · input"]
    o50["hooks.subscribe<br/>member · write · input"]
    o51["hooks.turn_on<br/>member · write · input"]
    o52["hooks.unsubscribe<br/>member · write · input"]
    o53["identity.verify<br/>member · write · input"]
    o54["invitations.accept<br/>person · write · input"]
    o55["invitations.decline<br/>person · write · unscoped"]
    o56["invitations.list<br/>owner · read · input"]
    o57["invitations.mine<br/>person · read · unscoped"]
    o58["invitations.revoke<br/>owner · write · input"]
    o59["invitations.send<br/>invitations · external · unscoped"]
    o60["invitations.send_to_organization<br/>invitations · external · unscoped"]
    o61["keys.issue<br/>member · write · input"]
    o62["keys.issue_agent<br/>member · write · input"]
    o63["keys.list<br/>member · read · input"]
    o64["keys.revoke<br/>member · write · input"]
    o90["members.grant<br/>owner · write · input"]
    o91["members.invite<br/>owner · write · input"]
    o92["members.mine<br/>member · read · unscoped"]
    o93["notes.call_off_reminder<br/>member · write · input"]
    o94["notes.count<br/>member · read · input"]
    o95["notes.create<br/>member · write · input"]
    o96["notes.export_csv<br/>member · read · input"]
    o97["notes.get<br/>member · read · input"]
    o98["notes.import<br/>member · write · input"]
    o99["notes.list<br/>member · read · input"]
    o100["notes.notify_followers<br/>member · write|external · input"]
    o101["notes.now<br/>member · read · input"]
    o102["notes.post<br/>member · write · input"]
    o103["notes.record_reminder_failed<br/>member · write · input"]
    o104["notes.remind_followers<br/>member · write|external · input"]
    o105["notes.restore<br/>member · write · input"]
    o106["notes.restore_attempted<br/>system · write · input"]
    o107["notes.schedule_reminder<br/>member · write · input"]
    o108["notes.since<br/>member · read · input"]
    o109["notes.summary<br/>member · read · input"]
    o112["orders.print_receipt<br/>member · write|external · input"]
    o113["organizations.accept<br/>person · write · parent"]
    o114["organizations.admin_invite<br/>platform-admin · write · platform"]
    o115["organizations.admin_members<br/>platform-admin · read · platform"]
    o116["organizations.close<br/>platform-admin · write · platform"]
    o117["organizations.create<br/>system · write · platform"]
    o118["organizations.grant<br/>owner · write · parent"]
    o119["organizations.members<br/>member · read · parent"]
    o120["organizations.name<br/>sign-in · read · parent"]
    o121["organizations.projects<br/>member · read · parent"]
    o122["organizations.register_client<br/>owner · write · parent"]
    o123["organizations.rename<br/>owner · write · parent"]
    o124["players.get<br/>anyone · read · unscoped"]
    o125["profile.contact<br/>person · read · unscoped"]
    o126["quotes.billed<br/>member · read · input"]
    o127["roles.define<br/>owner · write · input"]
    o128["roles.grant<br/>owner · write · input"]
    o129["roles.list<br/>member · read · input"]
    o130["short_code.receive<br/>system · write · input"]
    o131["short_code.route<br/>system · read · platform"]
    o132["sign_in.admit_client<br/>sign-in · read · input"]
    o133["sign_in.admit_organization_client<br/>sign-in · read · parent"]
    o134["sign_in.check_verification<br/>sign-in · external · unscoped"]
    o135["sign_in.decide<br/>sign-in · read · unscoped"]
    o136["sign_in.keep_guest_work<br/>sign-in · write · input"]
    o137["sign_in.send_email_code<br/>sign-in · external · unscoped"]
    o138["sign_in.send_text_code<br/>sign-in · external · unscoped"]
    o139["sign_in.send_verification<br/>sign-in · external · unscoped"]
    o140["sign_in.signed_out<br/>sign-in · write · unscoped"]
    o141["sign_on.claim_domain<br/>owner · write · input"]
    o142["sign_on.configure<br/>owner · write · input"]
    o143["sign_on.member<br/>sign-in · write · input"]
    o144["sign_on.provider<br/>sign-in · read · input"]
    o145["sign_on.route<br/>sign-in · read · platform"]
    o146["sign_on.verify_domain<br/>owner · write · input"]
    o147["sign_on.vouches<br/>sign-in · read · input"]
    o149["staff.grant<br/>platform-admin · write · platform"]
    o150["staff.grant_domain<br/>platform-admin · write · platform"]
    o151["subscriptions.charge<br/>system · write|external · caller"]
    o152["subscriptions.renew<br/>member · write · input"]
    o153["suppressions.holder<br/>platform-admin · read · platform"]
    o154["teams.history<br/>member · read · input"]
    o155["teams.publish_roster<br/>member · write · input"]
    o156["teams.rename<br/>member · write · input"]
    o157["tenants.found<br/>person · write · input"]
    o158["tenants.list<br/>platform-admin · read · platform"]
    o159["tenants.name<br/>sign-in · read · input"]
    o160["tenants.plan<br/>member · read · input"]
    o161["tenants.set_flag<br/>platform-admin · write · platform"]
    o162["tenants.set_plan<br/>platform-admin · write · platform"]
    o163["tenants.set_retention<br/>platform-admin · write · platform"]
    o164["texts.deliveries<br/>platform-admin · read · platform"]
    o165["texts.holds_number<br/>webhook · read · parent"]
    o166["texts.receive<br/>webhook · write · input"]
    o167["texts.replay<br/>platform-admin · write · platform"]
    o168["texts.route<br/>webhook · read · parent"]
    o169["trials.offer<br/>anyone · read · unscoped"]
    o170["waitlist.join<br/>anyone · write · unscoped"]
    o171["webhooks.point<br/>member · write · input"]
    o172["webhooks.send<br/>member · write|external · input"]
    s173(["notes.follow<br/>member · streams Examples.Contracts.NoteView · input"])
    s174(["notes.watch<br/>member · streams Examples.Contracts.NoteView · input"])
  end
  subgraph a10["Examples.Onboarding.Contracts"]
    o110["onboarding.checklist<br/>member · read · input"]
    o111["onboarding.start<br/>member · write · input"]
  end
  subgraph a16["Levee.Admin.Contracts"]
    o65["levee.clients.change_access<br/>levee.credentials.write · write · platform"]
    o66["levee.clients.issue<br/>levee.credentials.write · write · platform"]
    o67["levee.clients.list<br/>levee.credentials.read · read · platform"]
    o68["levee.clients.revoke<br/>levee.credentials.write · write · platform"]
    o69["levee.credentials.cancel<br/>levee.credentials.write · write · platform"]
    o70["levee.credentials.pending<br/>levee.credentials.read · read · platform"]
    o71["levee.credentials.redeem<br/>levee.credentials.write · write · platform"]
    o72["levee.events.drains<br/>levee.events.read · read · platform"]
    o73["levee.events.rejected<br/>levee.events.read · read · platform"]
    o74["levee.events.replay<br/>levee.events.write · write · platform"]
    o75["levee.inbound.list<br/>levee.deliveries.read · read · platform"]
    o76["levee.inbound.replay<br/>levee.deliveries.write · write · platform"]
    o77["levee.invitations.invite<br/>levee.directory.write · write · platform"]
    o78["levee.invitations.list<br/>levee.directory.read · read · platform"]
    o79["levee.invitations.revoke<br/>levee.directory.write · write · platform"]
    o80["levee.keys.issue<br/>levee.credentials.write · write · platform"]
    o81["levee.keys.list<br/>levee.credentials.read · read · platform"]
    o82["levee.keys.revoke<br/>levee.credentials.write · write · platform"]
    o83["levee.members.grant<br/>levee.directory.write · write · platform"]
    o84["levee.members.list<br/>levee.directory.read · read · platform"]
    o85["levee.members.revoke<br/>levee.directory.write · write · platform"]
    o86["levee.orgs.found<br/>levee.directory.write · write · platform"]
    o87["levee.orgs.list<br/>levee.directory.read · read · platform"]
    o88["levee.webhooks.list<br/>levee.deliveries.read · read · platform"]
    o89["levee.webhooks.replay<br/>levee.deliveries.write · write · platform"]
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
    t0[("agent_drive_connections<br/>isolation unknown")]
    t1[("bills<br/>isolation unknown")]
    t2[("campaign_estimates<br/>isolation unknown")]
    t3[("campaigns<br/>isolation unknown")]
    t4[("customers<br/>isolation unknown")]
    t5[("digests<br/>isolation unknown")]
    t6[("drive_connections<br/>isolation unknown")]
    t7[("notes<br/>isolation unknown")]
    t8[("onboarding_checklists<br/>isolation unknown")]
    t9[("operators<br/>isolation unknown")]
    t10[("platform_accounts<br/>isolation unknown")]
    t11[("reminders<br/>isolation unknown")]
    t12[("restore_attempts<br/>isolation unknown")]
    t13[("sent_messages<br/>isolation unknown")]
    t14[("sign_on_domains<br/>isolation unknown")]
    t15[("sign_on_providers<br/>isolation unknown")]
    t16[("subscriptions<br/>isolation unknown")]
    t17[("team_members<br/>isolation unknown")]
    t18[("teams<br/>isolation unknown")]
    t19[("tenant_connections<br/>isolation unknown")]
    t20[("tenant_webhooks<br/>isolation unknown")]
    t21[("text_lines<br/>isolation unknown")]
  end
  classDef unknown stroke-dasharray: 4 4
  class t0,t1,t2,t3,t4,t5,t6,t7,t8,t9,t10,t11,t12,t13,t14,t15,t16,t17,t18,t19,t20,t21 unknown
```

## Containers

What runs, the database its migrations make, and each vendor it declares, as C4.

```mermaid
C4Container
  title "Examples.Host"
  Container(a6, "Examples.Host", "Host", "173 operations, 2 subscriptions")
  Container(a14, "Examples.Tool", "Tool", "run as the database's owner")
  Container(a17, "Levee.Benchmarks", "Tool", "run as the database's owner")
  Container(a15, "Examples.Web", "Web", "")
  ContainerDb(db, "PostgreSQL", "", "22 tables its migrations make")
  System_Ext(v0, "acme", "a vendor")
  System_Ext(v1, "acme_agent_drive", "a vendor")
  System_Ext(v2, "acme_auth", "a vendor")
  System_Ext(v3, "acme_chat", "a vendor")
  System_Ext(v4, "acme_docs", "a vendor")
  System_Ext(v5, "acme_drive", "a vendor")
  System_Ext(v6, "acme_ledger", "a vendor")
  System_Ext(v7, "acme_lookups", "a vendor")
  System_Ext(v8, "acme_mail", "a vendor")
  System_Ext(v9, "acme_parts", "a vendor")
  System_Ext(v10, "acme_pay", "a vendor")
  System_Ext(v11, "acme_post", "a vendor")
  System_Ext(v12, "acme_quotes", "a vendor")
  System_Ext(v13, "acme_reports", "a vendor")
  System_Ext(v14, "acme_tenant_ledger", "a vendor")
  System_Ext(v15, "acme_texts", "a vendor")
  System_Ext(v16, "acme_verify", "a vendor")
  System_Ext(v17, "avm", "a vendor")
  System_Ext(v18, "aws_s3", "a vendor")
  System_Ext(v19, "aws_ses", "a vendor")
  System_Ext(v20, "billing", "a vendor")
  System_Ext(v21, "tenant_webhooks", "a vendor")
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
  Rel(a6, v16, "declares provider")
  Rel(a6, v17, "declares provider")
  Rel(a6, v18, "declares provider")
  Rel(a6, v19, "declares provider")
  Rel(a6, v20, "declares provider")
  Rel(a6, v21, "declares provider")
```
