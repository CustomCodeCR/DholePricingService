## [4.12.12] - 2026-12-31

- Aplica el nuevo permiso de lectura financiera de QUO y devuelve las condiciones de la revisión vinculada.

## [4.12.11] - 2026-12-31

- Permite cotizar carga aérea sin equipo y excluye días libres y cargos marítimos del costeo aéreo.

## [4.12.10] - 2026-12-31

- Exige evidencia de la revisión aceptada al reconstruir un evento de apertura para un IDTRA histórico.

## [4.12.9] - 2026-12-30

- Expone el desglose financiero de la revisión vinculada con las proyecciones de Pricing.

## [4.12.8] - 2026-12-30

- Finaliza borradores de cotización por el flujo existente, conserva las aprobaciones de margen y detecta revisiones concurrentes.

## [4.12.7] - 2026-12-30

- Recalcula volumen cobrable y costos LCL a partir de la evidencia operativa, incluso en borradores existentes.

## [4.12.6] - 2026-12-30

- Reemite confirmaciones QUO–IDTRA con identidad comercial y evidencia verificada.

## [4.12.5] - 2026-12-29

- Resuelve la identidad CRM de las cotizaciones y expedientes antes de buscar o confirmar vínculos QUO–IDTRA.

## [4.12.4] - 2026-12-29

- Localiza la QUO comercial por número o UUID y distingue elegibilidad, cliente, modalidad y alternativa.

## [4.12.3] - 2026-12-29

- Valida y proyecta múltiples IDTRAs confirmados por Operations, conserva referencias legacy y limita las revisiones operativas a su expediente.

## [4.12.2] - 2026-12-29

- Duplica tarifas y alternativas en borrador, conserva sus costos y valida la nueva vigencia por separado.

## [4.12.1] - 2026-12-28

- Recalcula el volumen cobrable, cantidades y costos de revisiones LCL con las medidas confirmadas por Operations. Recupera los borradores pendientes de aprobación.

## [4.12.0] - 2026-12-28

- Persiste y expone la identidad del solicitante de Operations en la bandeja de Pricing y en el detalle de la solicitud.

## [4.11.10] - 2026-12-28

- Recalcula medidas y cantidades de cobro al preparar una revisión solicitada por Operations.

## [4.11.8] - 2026-12-27

- Recupera conciliaciones aceptadas y aplica el filtro de trabajo pendiente en la consulta de la bandeja.

## [4.11.7] - 2026-12-27

- Recupera conciliaciones de revisiones preparadas y aceptadas aunque la solicitud volviera a revisión.

## [4.11.6] - 2026-12-27

- Reintenta la conciliación de revisiones comercialmente aceptadas mediante Outbox.

## [4.11.5] - 2026-12-27

- Valida decisiones confirmadas por valor e identifica las diferencias activas pendientes al guardar.

## [4.11.4] - 2026-12-27

- Persiste pesos e identidad por equipo aun cuando no existan líneas de mercancía, y conserva las decisiones en la recuperación.

## [4.11.3] - 2026-12-27

- Recibe envíos versionados de Operations, conserva las decisiones comerciales y notifica cada envío.

## [4.11.2] - 2026-12-27

- Verifica la delegación única del envío consolidado de Operations con motivo general opcional.

## [4.11.1] - 2026-12-27

- Coordina la versión de staging con la corrección de validación de costos de Operations y el envío comercial explícito.

## [4.11.0] - 2026-12-27

- Registra la recepción y notificación consolidada y retira solicitudes automáticas históricas con evidencia de origen y sin trabajo comercial.

## [4.10.20] - 2026-12-27

- Reenvía las revisiones comerciales aprobadas elegibles para recuperación con las reglas vigentes de conciliación.

## [4.10.19] - 2026-12-27

- Publica la categoría comercial y distingue Recolecta y Entrega del tipo genérico de transporte terrestre cuando consta su clasificación en el catálogo.

## [4.10.18] - 2026-12-27

- Incluye el proveedor de cargos cotizados de agente y distingue las monedas en la evidencia de conciliación.

## [4.10.17] - 2026-12-27

- Conserva el estado resuelto de las diferencias cuando la confirmación operativa llega antes de la solicitud original.

## [4.10.16] - 2026-12-27

- Permite decidir diferencias con una revisión preparada y valida el guardado y la reaprobación de las decisiones nuevas.

## [4.10.15] - 2026-12-27

- Permite continuar la evaluación de diferencias pendientes sobre una revisión comercial aceptada, preservando las decisiones registradas.

## [4.10.14] - 2026-12-27

- Admite los estados terminales de conciliación en PostgreSQL y reintenta las confirmaciones históricas.

## [4.10.13] - 2026-12-26

- Verifica la aprobación definitiva de la revisión y recupera su conciliación mediante Outbox.

## [4.10.12] - 2026-12-26

- Conserva la revisión vinculada durante las enmiendas y reintenta su conciliación mediante Outbox.

## [4.10.11] - 2026-12-26

- Recupera solicitudes con evidencia de una revisión comercial aceptada y republica la conciliación por Outbox.

## [4.10.10] - 2026-12-26

- Recupera conciliaciones aceptadas y habilita las diferencias nuevas sobre una revisión comercial ya vigente.

## [4.10.8] - 2026-12-26

## [4.10.9] - 2026-12-26

- Publica la revisión comercial aceptada y recupera conciliaciones verificables. Conserva las mercancías y sus vínculos operativos.

- Reintenta de forma idempotente la conciliación de la revisión aceptada de RENAPA y conserva la solicitud activa hasta la confirmación de Operations.

## [4.10.7] - 2026-12-26

- Compara valores comerciales normalizados y protege decisiones vigentes frente a confirmaciones tardías.

## [4.10.6] - 2026-12-26

- Conserva decisiones y huellas vigentes frente a confirmaciones tardías y formatos equivalentes de magnitudes.

## [4.10.5] - 2026-12-26

- Conserva reservas e historial durante enmiendas de conciliación y recupera aceptaciones vinculadas por el canal existente.

## [4.10.4] - 2026-12-26

- Conserva aplicaciones por valores de la discrepancia y republica aceptaciones documentadas de revisiones vinculadas.

## [4.10.3] - 2026-12-26

- Persiste el historial de decisiones por diferencia y retira de la bandeja las solicitudes devueltas, canceladas o consolidadas.

## [4.10.2] - 2026-12-26

- Serializa decisiones por campo y vincula margen, envío y aceptación a la revisión comercial preparada.

## [4.10.1] - 2026-12-25

- Persiste decisiones por campo y calcula importes por tramo con su base de cobro, informando las reglas faltantes.

## [4.10.0] - 2026-12-25

- Procesa confirmaciones de conciliación aunque llegue antes una actualización operativa y protege la revisión preparada hasta la aceptación.

## [4.9.0] - 2026-12-25

- Conserva el historial de decisiones y recibe las correcciones de Operations en la misma solicitud.

## [4.8.0] - 2026-12-25

- Publica el servicio y los anclajes de cada rubro de costo en las instantáneas de QUO para Operations.

## [4.7.0] - 2026-12-25

- Persiste las medidas físicas y cobrables de carga, recalcula cantidades de servicio y conserva la evidencia en snapshots y revisiones.

## [4.6.0] - 2026-12-25

- Registra validaciones totales o parciales y solicitudes de corrección por campo. Vincula la modificación de QUO con su reaprobación y conciliación automática.

## [4.5.0] - 2026-12-24 (MINOR; candidato Fase 1)

- Proyecta el alcance comercial contratado y sus evidencias en el snapshot aceptado de Pricing; sin modificar cotizaciones, importes ni reglas de venta.

## [4.4.13] - 2026-12-23 (PATCH P0; candidato)

- Confirma la reserva QUO ↔ IDTRA en ambos servicios, reintentos idempotentes y diagnóstico específico de conflictos. Caso real QUO-00000-001025 / IDTRA13107 pendiente de validación autenticada. Sin Dynamics, F10 ni migración relacional.

## [4.4.12] - 2026-12-23 (PATCH P0; candidato)

- Corrige búsqueda y reserva QUO ↔ IDTRA AIR/AirConsol, conserva LCL marítimo, evita aceptación con búsqueda pendiente. CI y validación real pendientes; sin Dynamics, F10 ni migración relacional.

## [4.4.11] - 2026-12-23 (PATCH P0)

- AIR/AirConsol excluyen validación marítima de carriers en creación y edición, con snapshot interno no aplicable compatible con PostgreSQL. Conserva agente, cargos, revisiones y reglas de otras modalidades. Pruebas de regresión y persistencia aislada; CI y staging pendientes.

## [4.4.10] - 2026-12-23 (candidato P0)

- Recuperación individual de Air-LCL automático, persistencia AIR, metadatos de ruta y reconciliación del checklist. Requiere CI, staging y verificación individual de IDTRA999.13066; excluye Dynamics, F10 y migración relacional.

## [4.4.9] - 2026-12-23 (candidato P0, CI/staging pendientes)

- Corrige la clasificación de cotizaciones Air-LCL: QUO-00000-001013 / IDTRA999.13066. Conserva el snapshot y exige evidencia independiente para LCL histórico; sin reparación masiva, Dynamics ni F10.

## [4.4.8] - 2026-12-22 (hotfix de alcance reducido)

- Priorizar la identidad operativa en el PDF y no anexar referencias históricas al vincular una QUO aceptada; diagnóstico de solo lectura.
- Pendiente la conciliación autenticada y confirmación integral de reservas preaceptación.

## [4.4.7] - 2026-12-22 (candidato)

- Hotfix P0 Inland: comparación contextual independiente Merchant/Naviera en FCL sin relajar validación financiera al guardar. CI y staging pendientes.

## [4.4.6] - 2026-12-21 (candidato)

- Validar la credencial exclusiva de itinerarios procedente del entorno canónico antes del despliegue, sin cambios de permisos de usuario ni contrato funcional.
- CI y staging pendientes.

## [4.4.5] - 2026-12-21 (candidato)

- Contrato interno exclusivo para fechas de calendario marítimo, autenticación técnica separada, preservando el endpoint comercial y Outbox transaccional.
- CI y staging pendientes; sin validación autenticada de producción por autorización expresa.

## [4.4.4] - 2026-12-21

- Orden comercial estable antes de paginar, independiente de IDTRA, con fechas persistidas por transición y respaldo histórico de creación.

## [4.4.3] - 2026-12-21

- Seguro automático: reutilizar el ID de USD validado y resolver por código financiero del catálogo, sin exigir que el código administrativo sea USD. Pruebas de regresión de persistencia y moneda requerida.

## [4.4.2] - 2026-12-21

- Seguro de carga: valor declarado, porcentajes y mínimos configurables; descripción automática idempotente y cálculo decimal del backend. CI y staging pendientes.

## [4.4.1] - 2026-12-21

- Validación de costos históricos contra el detalle persistido; validación de nuevas selecciones con catálogo actualizado y errores por cargo. El detalle identifica directamente el estado del catálogo sin filtros globales y las reglas admiten volumen CBM.

## [4.4.0] - 2026-12-20

- Evidencia comercial inmutable para carga aérea y límites de sobrepeso cotizados; sin alterar tarifas ni precios.

## [4.3.14] - 2026-12-19

- Persist notification intent with acceptance; wait for confirmed Operations binding and team, generate attached PDF and deduplicated mail; retry and alert independently of Dynamics delivery.

## [4.3.13] - 2026-12-18

- Remove the legacy own LCL ETD rejection and report signed remaining commercial capacity without changing commitments.
- Candidate: CI, authenticated staging and production checks pending.

## [4.3.12] - 2026-12-18

- Retry complete manual Dynamics enqueue and historical closure transactions with Npgsql execution strategy; verify ambiguous commits using stable job identity and reject changed binding projections.
- Resolve Operations authority outside transactional retries and isolate expiry reminder scopes per quotation.
- Exercise concurrent enqueue, rollback and serialization retry against PostgreSQL in CI; validate deployment credentials without logging values.
- Audit additional EF transaction sites; serialize retryable seller visibility and cost selection replacement, and atomically resolve competing tariff comparison decisions with fresh scoped contexts.
- Candidate: CI, staging, live Dynamics reconciliation and production validation pending.

## [4.3.11] - 2026-12-18

- Retry unconfirmed accepted QUO openings after prior replay completion or failure using bounded persistent backoff and the original commercial evidence.
- Reconstruct missing events only from a unique matching committed acceptance audit; preserve prior reservations and reject ambiguous evidence.
- Suppress stale cancelled acceptance events and route acceptance messages to the configured Operations consumer stream.
- Candidate: CI, staging and real QUO recovery remain pending.

## [4.3.10] - 2026-12-17

- Recover original acceptance events using the exact commercial revision, verified identity, and PostgreSQL timestamp precision; log the mismatching evidence field.
- Preserve existing confirmed/manual IDTRA assignments and explicit unlinks; expose confirmed Operations binding in seller views.
- Execute independent email and in-app expiry transactions within the Npgsql execution strategy, clearing failed tracked writes before retries.
- Candidate: CI, authenticated staging and production recovery verification pending.

## [4.3.9] - 2026-12-17

- Replay original durable acceptance events for missing confirmed bindings; retain live Dynamics binding and route recovery.
- Candidate only: fresh CI, authenticated staging and production recovery evidence pending.

## [4.3.8] - 2026-12-17

- Resolve the persisted Operations binding for discovery, enqueue, validation, retries and pre-send guard; trigger bounded outbox recovery without resending uncertain jobs.
- Reconciled with the existing 7.12.3 CRM/Pricing Inbox release in both target branches; fresh CI and real staging evidence pending. Do not merge or deploy.

## [4.3.7] - 2026-12-17

- Enrich accepted and historical road snapshots with exact Config-verified country metadata; preserve the stored CRM identity and legacy payload compatibility.
- Incomplete candidate only; staging and production not verified.

## [4.3.6] - 2026-12-17

- Preserve confirmed Operations case identifiers, normalize equivalent lookup identities when guarding delivery, and expose the Dynamics IDTRA in diagnostics.
- Candidate only: CI, real payload, authenticated staging, reconciliation and production authorization pending.

## [4.3.5] - 2026-12-17

- Draft: discover accepted QUOs by QUO number and current operational IDTRA; distinguish historical references and show blocked operational changes.
- Incomplete: Operations confirmation, authoritative reconciliation and writer guards still required. Do not integrate or deploy.

## [4.3.4] - 2026-12-17

- Persist operational case GUID and IDTRA separately from the Dynamics historical reference; publish link/unlink confirmations, audit and acceptance override.
- Candidate: .NET build, CI, authenticated staging and production pending.

## [4.3.3] - 2026-12-17

- Compare-and-set a single previous historical IDTRA on a verified unaccepted quote, using the existing Streams/Outbox request and audit. Reject accepted snapshots and ambiguous multi-IDTRA replacements.
- Candidate: CI and authenticated staging validation pending; no production changes.

## [4.3.2] - 2026-12-17

- Candidate: allow reservation of a validated existing Operations IDTRA for newly saved unaccepted QUOs awaiting management approval, retaining the existing durable stream and approval state. Add reservation status policy tests.
- Persistent replacement/unlink and staging validation remain pending.

## [4.3.1] - 2026-12-16

- Authorize commercial acceptance independently from IDTRA linkage, forbid Sales IDTRA mutation and preserve existing IDs.

## [4.3.0] - 2026-12-16

- Reserve existing IDTRA on Open/Sent QUO through the existing durable link worker; accepted QUO still uses the immutable accepted snapshot. CI pending.
- Candidate: protect explicit IDTRA assignment and commercial acceptance with Pricing role and dedicated permission. Pre-acceptance reservation pending. CI and staging pending.

## [4.2.6] - 2026-12-16

- Route Dynamics QUO delivery and diagnostics through the environment-local Gateway, log the actual API-hosted worker, and resume only confirmed pre-write authorization failures with the original job identity. CI and staging pending.

## [4.2.5] - 2026-12-16

- Replay the identified historical QUO with its persisted quotation and eligible completed same-option request attachment references, using a distinct durable correlation key. CI and staging pending.

## [4.2.4] - 2026-12-16

- Preserve single and multiple assigned IDTRAs on acceptance; suppress stale allocation events and replay verified historical identifiers idempotently. Invalid legacy identifiers remain for review. CI and staging pending.

## [4.2.3] - 2026-12-15

- Align component and native build metadata with coordinated Dhole 7.9.5 recovery; preserve existing application behavior and require CI/staging before production promotion.

## [4.2.2] - 2026-12-15

- Apply the shared Reports machine credential overlay in staging and production. Validate all three independent credential mappings against the running Reports API before replacing Pricing containers. Preserve Dynamics, lease, exact-image, PDF and realtime checks. CI and staging pending.

## [4.2.1] - 2026-12-15

- Explicitly recover the authenticated owner’s Operations QUO reservation without permitting foreign lease takeover; preserve the existing revision evidence and shared wizard. CI and authenticated staging pending.

## [4.2.0] - 2026-12-15

- Project separate HBL maritime freight, origin EXW charges and exact Panama–Costa Rica international road freight from authorized QUO sale subtotals. Never expose internal costs or combine currencies.

## [4.1.12] - 2026-12-15

- Verify the Pricing lease and exact legacy request before forwarding explicit recovery through the common Operations/Sales modification endpoint. Allow resolving the canonical existing commercial review by its case, rate and business request identity.

## [4.1.11] - 2026-12-15

- Resolve the exact historical Operations review Incoterm from its catalog identity without rewriting immutable Pricing snapshot JSON. Expose a separate verified reference code and retain the existing revision/lease contracts.

## [4.1.10] - 2026-12-15

- Recover authorized HBL international freight sale from the linked accepted QUO without exposing internal costs; preserve commercial handoff 7.8.9.

## [4.1.9] - 2026-12-15

- Include persisted inland pickup and delivery locations in immutable rate revision snapshots used by the shared commercial modification handoff. Existing revisions remain immutable; no backfill of unknown addresses from current quotes.

## [4.1.8] - 2026-12-15

- Recover original persisted historical operational discrepancy evidence and exact accepted revision through existing messaging; preserve identity and verified EXW pickup. Full request lifecycle parity remains outside this patch.

## [4.1.7] - 2026-12-15

- Share the existing seller modification POST entry point with Operations while preserving seller authorization and accepted-quote restrictions. Delegate case-authorized, revision-bound Operations submissions to the existing transactional command; preserve retry and reconciliation semantics. Coordinated CI and staging pending.

## [4.1.6] - 2026-12-15

- Separate hosted PR image validation from staging and production deployment triggers. Preserve EF migration checks and both image builds, with no PR artifact export. Retain exact-commit images, host lease, health checks and Reports smoke tests for deployments. Upgrade staging actions to Node.js 24 compatible releases; production action versions unchanged pending runner verification. CI and staging pending; production not authorized.

## [4.1.5] - 2026-12-15

- Expose the exact current accepted QUO revision through opt-in historical reference lookup without creating a history row or replacing a different revision. Coordinated CI and authenticated staging acceptance pending.

## [4.1.4] - 2026-12-15

- Validate the optional preferred Pricing step against immutable Operations evidence and expose the derived step without changing historical requests. Coordinated candidate; CI and authenticated staging pending.

## [4.1.3] - 2026-12-14

- Route legacy EXW recovery requests explicitly to the Operations Redis stream in the Pricing publisher configuration. Preserve the original work item, lease and immutable accepted-quote safeguards. CI and authenticated staging acceptance required.

## [4.1.2] - 2026-12-14

- Request verified recovery of linked pending legacy EXW pickup through the existing Pricing lease and transactional outbox; preserve existing work item identity and commercial decision safeguards when Operations delivers canonical evidence. Candidate 7.5.7; CI and staging pending.

## [4.1.1] - 2026-12-14

- Resolve operational charge currency from the active Config catalog Value by CurrencyId. Never return internal identifiers or assume a currency when the reference is invalid.

## [4.1.0] - 2026-12-14

- Expose contextual operational charge metadata without financial amounts, using the existing quote matcher and catalog supplier. Ecosystem 7.4.0; CI and staging pending.

## [4.0.4] - 2026-12-13

- Align HTTP/1 and HTTP/2 request header limits with the bounded 128 KiB granular JWT budget used by Gateway and Auth. Retain all existing authorization, realtime and request body limits. CI/staging pending.

## [4.0.3] - 2026-12-13

- Isolate staging pull-request builds from the serialized deployment concurrency group; restrict host deploys to develop. Retain host lease, migrations, Reports PDF smoke and all existing deployment safeguards. CI and staging pending.

## [4.0.2] - 2026-12-13

- Diagnose Pricing-to-Reports deployment smoke failures without logging credentials or response bodies. Validate matching independent machine credentials, bound HTTP timeouts, report HTTP status, and require PDF signature; retain deployment lease and fail closed. Coordinated candidate 7.0.23, CI and staging pending.

## [4.0.1] - 2026-12-13

- Reconciled production history with granular scopes, accepted quote withdrawal, commercial freight policies and durable realtime candidate.
- Restored hosted PR-only builds, exact artifact retry and SLO instrumentation; retained host lease and dedicated Reports credential. Smoke reports use container-local temporary files.
- Restored master-only release CI, regression test and historical release records; runtime/staging validation pending.

## [4.0.0] - 2026-12-13 (breaking authorization candidate)

- Use separate fail-closed machine credentials for Reports template, grouped quote and tabular generation. Send credentials per request, reject missing or reused credentials, disable redirects and update deploy smoke configuration. Coordinated Reports deployment and protected environment provisioning required; CI/staging pending.

## [3.0.0] - 2026-12-13 (breaking candidate batch 91)

- Require distinct fail-closed machine credentials for extraction imports and learning context. Preserve payloads and idempotency. Coordinated client migration, key provisioning and CI/staging required.

## [2.17.0] - 2026-12-13 (candidate batch 89)

- Add eight independent status, LCL and expired approval endpoint gates. Retain conditional commercial checks, supervisor identity, ownership, idempotency and outbox. Sensitive approval grants require explicit staging provisioning; CI and staging pending.

## [2.16.0] - 2026-12-13 (candidate batch 88)

- Add seven independent dashboard and read/calculation endpoint permissions; retain original administrative checks, DTOs and handlers. Auth baseline and role migration, CI and staging pending.

## [2.15.0] - 2026-12-13 (candidate batch 87)

- Segregate three operational quotation read endpoints; preserve logistics-only projections. Coordinated CI, consumer verification and staging pending.

## [2.14.0] - 2026-12-13 (candidate batch 86)

- Segregate 15 competitor tariff and competitor analysis endpoints. Preserve existing handlers, input validation, import processing, storage references and idempotency. CI and coordinated staging pending.

## [2.13.0] - 2026-12-13 (candidate batch 85)

- Segregate 16 core quotation endpoints, CRM account/lead reads and privileged historical reconciliation. Retain SuperAdmin filters, handlers, idempotency and realtime contracts. CI and coordinated staging pending.

## [2.12.0] - 2026-12-13 (candidate batch 84)

- Require 17 independent Pricing–Dynamics synchronization endpoint scopes. Keep original inspection and administrative recovery handler checks, revision validation, deduplication and durable delivery unchanged. CI and coordinated staging pending.

## [2.11.0] - 2026-12-13 (candidate batch 83)

- Require eight independent action scopes on comment edits, IDTRA assignment, expired-update requests and operations-review lease/revision routes; retain existing handler authorization, business checks and outbox. CI and coordinated staging pending.

## [2.10.0] - 2026-12-13 (candidate batch 82)

- Require 13 independent scopes for rate-term items, LCL sources, Panama continuation, manual freight, CABYS, rate comments and update eligibility. Preserve handlers, routes, and idempotency; grant migration and coordinated validation pending.

## [2.9.0] - 2026-12-13 (candidate batch 81)

- Require 20 independent LCL consolidation, FOB scenario, route matrix, destination automation and schedule endpoint scopes. Align dormant duplicate mappings without counting them twice. Preserve handlers and idempotency; coordinated Auth migration, consumers and staging pending.

## [2.8.0] - 2026-12-13 (candidate batch 80)

- Require 17 independent imported-rate scopes for list, selection, detail, extraction, review, approval, rejection, POE assignment, deletion and inactivation. Preserve routes, handlers, idempotency and antiforgery metadata. Coordinated grant migration and staging pending.

## [2.7.0] - 2026-12-13 (candidate batch 79)

- Segregate 28 Pricing cost, logistics news, commercial term, free-day, rate-term-block and FTL tariff endpoints. Keep handlers, idempotency and REST routes intact; migration, consumers, CI and staging require coordinated validation.

## [2.6.0] - 2026-12-13 (candidate batch 78)

- Require ten independent scopes on specialized cost reads, export, route relations, payees and logistics-news writes. Preserve REST, idempotency, cache invalidation and current business logic. Auth grant migration and coordinated staging required; no production deployment.

## [2.5.0] - 2026-12-13 (candidate batch 72)

- Require four exact rate comparison endpoint scopes. Preserve the additional FCL import conversion permission, idempotency, approval flags, comparison state checks and transaction. REST and realtime contracts unchanged; CI and staging pending.

## [2.4.0] - 2026-12-13 (candidate batch 71)

- Separate nine Market Benchmark and Auto Pricing endpoint permissions, including coverage and recalculation. Preserve existing business handlers, REST contracts and event behavior. Coordinated Auth rollout, CI and staging pending.

## [2.3.0] - 2026-12-13 (candidate batch 68)

- Add twelve independent commercial visibility and report endpoint scopes. Preserve existing seller ACLs, report access predicates, financial category restrictions and assignment administration. Shared authenticated rate-options remains pending consumer review. No REST shape or realtime contract changes; coordinated Auth/Web CI and staging required.

## [2.2.0] - 2026-12-13 (candidate batch 63)

- Add 30 independent request, editing-lease and seller endpoint policies; preserve handlers, idempotency, ownership, seller visibility, commercial state and outbox. Coordinated Auth rollout required; general status and dashboards require a separate audit. CI/staging pending.

## [2.1.0] - 2026-12-13 (candidate batch 55)

- Require 14 independent rate scopes while preserving endpoint handlers and idempotency.

## [2.0.0] - 2026-12-12 (partial candidate; not deployable)

- MAJOR, batch 35: require the exact Pricing route inventory machine scope and source/target claims. Reject legacy, wildcard-only, user sessions and impersonation. Coordinated Gateway rollout required; business REST, pricing calculations, Redis and outbox contracts unchanged.

## [1.40.1] - 2026-12-11 (candidate)

- PATCH: authorize accepted QUO withdrawal independently of notification recipient lookup. Preserve actor, reason, original QUO/IDTRA and transactional audit/outbox; resolve exactly two explicitly scoped recipients at worker dispatch with existing durable retries, no fallback. Distinguish missing permission from invalid status and suppress repeated terminal effects. Upgrade worker before API. Regression tests added; CI/staging pending.

## [1.40.0] - 2026-12-10 (candidate, incomplete)

- MINOR: validate RoRo/Break Bulk freight separately from FCL equipment allocation; accept explicit PerShipment or PerCbm, reject mixed/imported equipment freight; require physical dimensions and retain physical CBM without LCL dead space. Regression tests added. End-to-end wizard/quote/Operations and CI/staging pending.

## [1.39.0] - 2026-12-09 (candidate)

- MINOR DH-20261209-SHARED-CONSOLIDATION-ITINERARIES-3300: calendario operativo de consolidados marítimos propios con fecha de corte, ETD y revisión optimista; proyección de solo datos logísticos, sin costos ni tarifas. Trigger transaccional emite cambios de calendario desde las rutas existentes y backfill; campo de corte integrado en el editor Pricing y protección de edición con revisión; invalidación realtime de lista de Pricing. CI y staging pendientes.

## [1.38.1] - 2026-12-09

- PATCH: incluir QuoNumber, RateCode y RateName en las autorizaciones de tarifas vencidas pendientes, sin cambios de permisos, decisión, persistencia ni outbox.
- Release DH-20261209-EXPIRED-RATE-COMMERCIAL-REFERENCE-3293; CI y staging pendientes.

## [1.38.0] - 2026-12-09

- Extend the authorized Operations consolidation catalog with non-financial booking, ETD, carrier, equipment and route labels for own LCL.

## [1.37.0] - 2026-12-07 · DH-20261207-OPERATIONS-2027-3100

- MINOR (partial candidate): add tenant- and explicit-scope-guarded aggregated operations review status endpoint for future closure checks, without commercial evidence or write permissions. Existing acceptance, leases, review and pricing mutations unchanged. CI/staging pending.
- CI recovery: enable direct candidate-branch triggers for PostgreSQL continuity and .NET build/tests; retain the existing PR gates and all test commands. Original run 47900033654 failed before creating any job; this is a retry path, not evidence of a passing test.

## [1.36.0] - 2026-12-07

- Selección manual persistente ALL IN por cotización, compatible con el cálculo automático histórico y con el PDF comercial, sin modificar rubros internos. Release DH-20261207-PRICING-MANUAL-ALLIN-380.

## [1.35.40] - 2026-12-07

- PATCH DH-20261207-DYNAMICS-REVISION-ORDER-353: ordenar entregas Dynamics por revisión de RateId, impedir reintentos históricos después de que una revisión posterior inicia entrega y conservar evidencia de conciliación. Mantiene aceptación, idempotencia, UPSERT y estados de error. Prueba de cola PostgreSQL incorporada; CI y staging pendientes.

## [1.35.39] - 2026-12-04

- PATCH DH-20261204-PRICING-CLIENT-REASSIGNMENT-306: permitir cambiar la cuenta/prospecto CRM desde una edición autorizada de QUO, conservar protecciones de vinculación histórica y registrar identidades anterior/nueva en historial y auditoría. Pruebas de dominio incorporadas; CI y staging pendientes.

## [1.35.38] - 2026-12-04

- PATCH DH-20261204-PRICING-FCA-PICKUP-1952: FCA LCL permite referencia Guangzhou para POL chino sin matriz con fallback explícito, sin recolecta automática. CI y staging pendientes.

## [1.35.37] - 2026-12-03 · DH-20261204-DYNAMICS-HISTORICAL-CLOSE-DB-1891

- PATCH: evitar materialización EF de registros históricos en cierre de revisiones Dynamics; leer solo autoridad y estado de trabajo, revalidar bajo bloqueo transaccional y conservar evidencia previa. Diagnóstico de fallo por etapa y traceId. No reenvía ni encola cotizaciones. Pruebas de autoridad añadidas; CI, PostgreSQL real y staging pendientes.

## [1.35.36] - 2026-12-03 · DH-20261203-DYNAMICS-CLOSE-SUPERSEDED-1888

- PATCH: cerrar una revisión histórica como Superseded exclusivamente con prueba de no aplicación de todas sus generaciones en Dynamics Connector. Conserva auditoría y no reenvía, no encola ni simula éxito de venta. CI y staging pendientes.

## [1.35.35] - 2026-12-03 · DH-20261203-DYNAMICS-REVISION-RECONCILIATION-1886

- PATCH: conciliar explícitamente una revisión histórica de Dynamics mediante evidencia de solo lectura, sin reenviar ni cambiar la aceptación actual. Exponer estado comercial actual y revisión conciliada. CI y staging pendientes.

## [1.35.34] - 2026-12-02 · DH-20261202-SELLER-MODIFICATION-EDIT-NO-REAUTH

- PATCH: eliminar la reautorización de vencimiento en PUT de una modificación existente; conservar exclusivamente la autorización registrada al crearla. El POST de nueva modificación conserva la autorización obligatoria. No altera revisión, propietario, CAS, Outbox ni SLA. Guardas de regresión actualizadas; CI y staging pendientes.

## [1.35.33] - 2026-12-02 · DH-20261202-SELLER-MODIFICATION-HISTORICAL-EXPIRY

- PATCH: evaluar el vencimiento de solicitudes de modificación existentes según RequestedAtUtc y la vigencia de la revisión original, sin aprobación retroactiva. Mantener autorización para nuevas solicitudes vencidas y las protecciones CAS/Outbox. Pruebas de regresión añadidas; CI y staging pendientes.

## [1.35.32] - 2026-12-02 · DH-20261202-SELLER-EXPIRED-MODIFICATION-500

- PATCH: validar metadatos históricos, conservar la autorización de renovación por revisión, evitar escrituras rechazadas por CAS y devolver 503 si Auth/Notificaciones no están disponibles. Pruebas de regresión incorporadas; CI/staging pendientes.

## [1.35.31] - 2026-12-02 · DH-20261202-SELLER-MODIFICATION-RETRY

- PATCH: execute seller modification writes and durable realtime Outbox within the Npgsql retry strategy. Keep original compare-and-swap, ownership, QUO revision, SLA, and Pricing lease safeguards; discard rolled-back Outbox entries and reconcile ambiguous commits without republishing. CI and authenticated staging pending.

## [1.35.30] - 2026-12-02 · DH-20261202-OPERATIONS-MODIFICATION-REAPPROVAL

- PATCH candidate: persist exact prepared Operations quote revision; require normal commercial send and client acceptance before reconciliation. Reject stale/unsent approval, clear preparation on amended evidence, recover accepted revisions through durable Outbox. CI and authenticated staging pending.

## [1.35.29] - 2026-12-02 · DH-20261202-OPERATIONS-REVIEW-AMENDMENT

- PATCH candidate: accept explicitly versioned Operations review amendments in the same work item, ignore older deliveries, revoke outdated leases and publish existing realtime invalidation. Include amendment version in decisions and reject recovery of pre-amendment quote revisions. Coordinated candidate only; CI and staging required.

## [1.35.28] - 2026-12-02 · DH-20261202-PRICING-LOW-MARGIN-NOTIFICATION-ACL

- PATCH: restringir el correo y la notificación interna de margen bajo a usuarios activos con permiso explícito de aprobación; excluir el rol Vendedor y sus direcciones compartidas, sin fallback a solicitante o creador. Mantener entrega comercial independiente y correlación Outbox. Pruebas de regresión incorporadas; CI/staging pendientes.

## [1.35.27] - 2026-12-02 · DH-20261202-ALL-IN-MULTIMODAL-ONLY

- PATCH: exigir POE Panamá y POD distinto de Panamá para ALL IN FCL, sin excepción por modalidad o etiqueta histórica; POE sintético de Panamá conserva la misma condición. CI y staging pendientes.

## [1.35.26] - 2026-12-02 · DH-20261202-ALL-IN-MULTIMODAL-ONLY

- PATCH: ALL IN exclusivo de FCL multimodal; las rutas marítimas directas conservan el desglose comercial, incluso con indicadores históricos erróneos. No cambia importes, rutas ni contratos REST/realtime.
- CI y staging pendientes; sin autorización de producción.

## [1.35.25] - 2026-12-02 · DH-20261202-SELLER-COMMERCIAL-CONTEXT-UNIT-WEIGHTS

- PATCH: recuperar información logística para Ventas, distinguir fuentes y mantener intactos los importes de la revisión publicada.
- Persistir y restaurar pesos individuales FCL/FTL al crear, editar, duplicar y modificar solicitudes; comparar redistribuciones con igual peso total.
- Candidato 1.172.4; CI y staging pendientes.

## [1.35.25] - 2026-12-02 · DH-20261202-SELLER-COMMERCIAL-CONTEXT-WEIGHTS

- PATCH: recuperar datos logísticos del vendedor identificando su fuente, preservar la revisión comercial publicada y guardar los pesos por contenedor y totales en FCL/FTL desde creación, edición y modificación.
- Candidato 1.172.4; CI, staging y promoción pendientes.

## [1.35.24] - 2026-12-02 · DH-20261202-SELLER-EDIT-PENDING-MODIFICATION

- PATCH: editar solicitudes de modificación pendientes desde el dashboard y detalle del vendedor reutilizando el wizard y la API PUT. Conservar QUO, ID, revisión original, SLA y estado de trabajo; validar titularidad y reserva de Pricing, recalcular diferencias y notificar por outbox.
- Candidato 1.172.3; CI, staging y promoción pendientes.

## [1.35.23] - 2026-12-02 · DH-20261202-PRICING-DIRECT-SELLER-PROJECTION

- PATCH: separar presentación ALL IN de la ruta real vía Panamá; restaurar campos comerciales autorizados del vendedor sin mezclar revisiones ni exponer costos internos.
- Candidato 1.172.2; CI, staging y promoción pendientes.

## [1.35.21] - 2026-12-01

- Route staging/production jobs to dedicated runner pools, coordinate shared host deployment leases and remove per-deploy image pruning. Preserve health checks, migrations and runtime contracts.

## [1.35.20] - 2026-12-01

- Preserve hosted Pricing EF verification and immutable image builds; bound artifact downloads to two one-minute attempts, clean incomplete transfers, verify checksum and fail before container changes if transfer fails. Record 300-second SLO including queue.

## [1.35.19] - 2026-11-30

- PATCH: entrega automática de revisión guardada de Operations y snapshot operativo sin ventas para conciliar cambios de ruta, Incoterm, recolecta y costos. Mantiene endpoint de reintento y control de identidad. CI y staging pendientes.

## [1.35.18] - 2026-11-30

- PATCH: SLA de Operations basado en recepción original y prioridad (24/48 h); reserva persistente de dos minutos, renovación, liberación y estado de trabajo; reutiliza invalidaciones realtime de Pricing. Migración aditiva y pruebas de dominio. CI y staging pendientes.

## [1.35.17] - 2026-11-30

- PATCH: resolver evidencia histórica de aceptación antes de clasificar el estado comercial en reporte y Excel; una revisión no retira la venta. Mantener cancelaciones, rechazos, MultiQUO y permisos existentes; no mutar datos ni montos. Reconocer ambos contratos Outbox, persistir primera aceptación y proteger fecha/eliminación comercial en PostgreSQL; pruebas de migración PostgreSQL 16. CI y staging pendientes.

## [1.35.16] - 2026-11-30

- PATCH: ALL IN exclusivo de FCL; ignorar flags históricos en LCL, FTL, LTL y aéreo, incluso para PDF y revisiones. Sin cambios económicos ni migraciones.

## [1.35.15] - 2026-11-30

- PATCH: recuperar fecha histórica de aceptación de QUO con IDTRA válido desde Outbox o última modificación como respaldo; reparación transaccional e idempotente con auditoría; excluir duplicados y registros ambiguos. CI, ensayo PostgreSQL y staging pendientes.

## [1.35.14] - 2026-11-30

- PATCH: ALL IN obligatorio en multimodal o POD final fuera de Panamá, incluyendo cotizaciones existentes y MultiQUO. Conservar rubros, impuestos, monedas y control de conversión. CI y staging pendientes.

## [1.35.13] - 2026-11-30

- PATCH: publicar alias de moneda verificados mediante Config para conciliación de la revisión guardada de Operations. Conserva cambios concurrentes de Ventas. CI y staging pendientes.

## [1.35.12] - 2026-11-30 · DH-20261130-SALES-INTEGRITY-V2

- Preservar primera aceptación e importes comerciales, impedir retiro no autorizado, resolver destinatarios vía Auth sin variables nuevas y mantener Outbox. Integrar cambios concurrentes de Operations sin sobrescribirlos. CI y staging pendientes.

## [1.35.11] - 2026-11-30

- PATCH: corregir HTTP 500 de las rutas de decisión y conciliación de revisión de Operations causado por una transacción manual incompatible con NpgsqlRetryingExecutionStrategy. La solicitud, el Outbox y la invalidación realtime se guardan en una sola transacción implícita de EF. Conserva permisos, control de concurrencia y recuperación de revisiones existentes. Regresión estructural incorporada al CI.

## [1.35.10] - 2026-11-30

- PATCH DH-20261130-OPERATIONS-SAVED-REVISION: retorno al IDTRA tras guardar una revisión operativa persistida, entrega durable y conciliación de costos verificables por identidad, revisión, rubro, moneda, cantidad e importe. Conserva aceptación comercial original, historial, permisos y estados de aprobación. Reintentos sin guardar otra revisión. CI, migración y staging pendientes.

## [1.35.9] - 2026-11-30 · DH-20261130-SALES-INTEGRITY

- PATCH candidato parcial: preservar la primera fecha de aceptación al revisar una QUO y mantener las revisiones pendientes en el reporte comercial estándar.
- Prueba de regresión de fecha ajustada; notificaciones, reconciliación histórica, manifiesto coordinado, CI y staging pendientes. No integrar ni desplegar este candidato incompleto.

## [1.35.8] - 2026-11-30 · DH-20261130-COMMERCIAL-ACCEPTANCE-DASHBOARD

- PATCH: conservar fecha de creación y grupo comercial al elegir/aceptar una alternativa; supervisión contabiliza una sola QUO por grupo, sin alterar autorización ni decisiones existentes.
- CI y validación autenticada en staging pendientes.

## [1.35.7] - 2026-11-30

- Persistir y exponer evidencia estructurada opcional de revisiones operativas, migración aditiva y enriquecimiento idempotente de solicitudes históricas. CI y staging pendientes; producción no autorizada.

## [1.35.6] - 2026-11-29

- Ampliar la consulta de revisiones de Operations con filtro de activas, búsqueda por identificador y contexto de la QUO aceptada, preservando la autorización y el contrato REST existente. CI y validación de staging pendientes; producción no autorizada.

## [1.35.5] - 2026-11-29

- Publicar invalidación de lista Pricing en Outbox al recibir o resolver revisión de Operations; corregir destino Redis realtime para listas, filtro de solicitudes y número QUO en REST. CI y validación de staging pendientes; no producción.

## [1.35.4] - 2026-11-28 (unpublished candidate)

- Reject conflicting replay identities for Operations pricing review requests; preserve existing commercial workflow.
- QA, tag verification, staging and scope acceptance pending; production not authorized.

## [1.35.3] - 2026-11-27

- DH-20261127-PRICING-HOSTED-BUILD: move EF validation, NuGet restore and container builds to GitHub-hosted runners; transfer checksum-verified commit-tagged images to self-hosted deployment, retaining production credential, FTL mapping and health checks. CI/staging pending.

## [1.35.2] - 2026-11-27

- DH-20261127-DYNAMICS-FTL-26-7TON: Map the 26-foot / 7-ton FTL source to the existing 26-inch-labelled FTL category explicitly; preserve original equipment description, totals and idempotency. Add environment regression coverage. CI and staging pending.

## [1.35.1] - 2026-11-27
- Expose a cost-free Operations consolidation catalog and resolve the exact own-LCL name from accepted QUO markers in the transactional outbox.
- Include positively identified equipment overweight in accepted quote snapshots; unknown data remains null. Candidate CI and staging pending.

## [1.35.0] - 2026-11-27

- MINOR: lectura dedicada de QUO aceptadas para Operations, con proyección logística explícita sin importes, costos ni márgenes. CABYS acepta scope operativo independiente. Las rutas comerciales conservan autorización original. CI y staging pendientes.

## [1.34.0] - 2026-11-26

- MINOR: DH-20261126-PRICING-CATEGORY-REPORT. Scope dedicado para exportar las nueve columnas del reporte por categorías; mantiene la protección y el formato detallado del reporte comercial. CI y staging pendientes.

## [1.33.0] - 2026-11-25

- Process explicit Operations QUO link requests via Redis and transactional outbox, validate accepted alternative/customer/modality, append IDTRA without overwriting prior identifiers. CI/staging pending.

## [1.32.0] - 2026-11-25

- MINOR: exportación comercial de todos los estados, selección múltiple y autofiltro Excel; conserva los reportes predeterminados y básico. CI y staging pendientes.

## [1.31.3] - 2026-11-25

- DH-20261125-OWN-LCL-WIZARD-BUNDLE: load own LCL destination costs via the same hydrated wizard bundle query for preview/create/update. Add optional compatible destination projection to wizard-bundle. Keep approved four-charge scope and explicit fallback provenance. CI and staging pending.

## [1.31.2] - 2026-11-25

- DH-20261125-OWN-LCL-APPROVED-REFERENCE: use the existing approved USD 912 four-charge reference for Maersk/Balboa only when the live matrix cannot resolve all four. Preserve live matrix priority, editable project totals and other routes. Explicit source/version; regression test; no database writes or schema changes.

## [1.31.1] - 2026-11-25

- DH-20261125-OWN-LCL-MAERSK-BALBOA: resolve approved destination rows across recreated IDs using unique exact semantic name and approved amount, normalize Maersk/Balboa aliases, and respect multi-mode cost restrictions. Preserve fail-closed validation and existing REST contracts. Expose the canonical pricing-line template before a consolidation exists. Regression tests added; CI/staging pending.

## [1.31.0] - 2026-11-24

- Extend the accepted Pricing snapshot with persisted warehouse, route codes, pickup locations, cargo and contractual terms, consolidation agent references and canonical commercial cost quantities/subtotals while preserving original detail values. No changes to customer pricing calculations or acceptance conditions. CI and staging pending.

## [1.30.0] - 2026-11-24

- Publish one durable accepted-quote event per explicit IDTRA in comma-separated historical and newly accepted quotations. Preserve identifiers and revision; reject ambiguity.
- CI and staging verification pending.

## [1.29.11] - 2026-11-24

- DH-20261124-PRICING-HISTORICAL-EDIT: conservar ClientAccountId/ClientLeadId al duplicar tarifas editables o idénticas. Aplicar tarifario conserva la selección CRM explícita; no inventa vínculos para una fuente sin CRM. Pruebas de regresión añadidas; CI y staging pendientes.

## [1.29.8] - 2026-11-24 · DH-20261124-GLOBAL-COMMERCIAL-ACTIONS

## [1.29.10] - 2026-11-24

- DH-20261124-EXPIRED-APPROVAL-TRANSACTION: execute both expiry approval writes inside the configured EF/Npgsql execution strategy, preserving atomic reason/history and notification outbox. Reconcile ambiguous commits and reset tracked outbox state before retry. Extend existing CI transaction regression guard.


## [1.29.9] - 2026-11-24

- DH-20261124-EXPIRED-APPROVAL-ACCESS: allow only GET/POST expiry approval routes to reach their own ownership/permission checks instead of generic Pricing seller visibility. Preserve revision-bound history and atomic supervisor System/Email Outbox; explicit denial messages and regression tests.


- Permite solicitar modificación, actualización vencida y aceptar/rechazar alternativas de cotizaciones ajenas con scopes view-all y create. Conserva las restricciones de estado y la recepción/cancelación del titular; registra el solicitante delegado sin convertirlo en propietario. REST y realtime existentes; CI/staging pendientes.

## [1.29.6] - 2026-11-24 · DH-20261124-OPENINGS-IDTRA-GUARD

## [1.29.7] - 2026-11-24

- DH-20261124-SELLER-EXPIRED-RENEWAL: exigir aprobación de jefatura por revisión al cargar y enviar una modificación de vendedor vencida; permitir renovación sin cambios de carga, conservar motivo e historial y notificar la decisión por el sistema existente. Recordatorios de correo y sistema de 1 día existentes se conservan.
- Candidato pendiente de CI y staging.

- PATCH: omite correos de Apertura y avisos sin PDF si existe IDTRA actual o histórico; no confunde omisión con fallo de aceptación. Verifica nuevamente antes de Outbox y antes de publicar eventos pendientes; conserva reenvío comercial de QUO y eventos operativos.
- Pruebas de política y selección del evento; CI, entrega y staging pendientes. Versión global candidata 1.124.4.

## [1.29.5] - 2026-11-24 · DH-20261124-PRICING-SENT-CRM-FIX

- PATCH: el permiso CRM adicional no obliga a vincular una cuenta para el envío estándar autorizado por Pricing. Se conserva la verificación CRM de cuentas vinculadas y destinos explícitos; los usuarios con permisos exclusivamente CRM siguen sujetos a la verificación de cuenta. Sin cambio REST, Outbox ni schema.
- Pruebas de regresión de matriz de permisos; CI/staging pendientes. Versión global candidata 1.124.3.

## [1.29.3] - 2026-11-24 · DH-20261124-SELLER-ACCEPTANCE-FIX

- PATCH: separa las reglas de aceptación/rechazo y cancelación del vendedor; corrige el mensaje de conflicto. Backport del flujo de decisión sobre revisión publicada para master, manteniendo autorización, aprobación de margen, alternativa seleccionada e idempotencia. IDTRA opcional. No se envía el PDF de un borrador posterior en el flujo de aceptación directa.
- Pruebas de matriz de transiciones; CI y staging pendientes. Versión global candidata 1.124.1.

## [1.29.2] - 2026-11-24

- PATCH: incluir nombres de Incoterm y moneda, dirección de recolecta, referencias, vigencia, días libres y tránsito en snapshot de aceptación sin modificar la QUO.

## [1.29.1] - 2026-11-24

- PATCH: ejecutar transacciones del importador IDTRA dentro de Npgsql execution strategy, conservar idempotencia Outbox y aislar fallos por QUO para que un registro no reinicie el worker.

## [1.29.0] - 2026-11-24 · DH-20261124-OPS-HISTORICAL-IDTRA

- MINOR candidato: worker opt-in para reemitir snapshots de QUO históricas definitivamente aceptadas con IDTRA numérico único; identifica la alternativa seleccionada, conserva datos Pricing y utiliza Outbox idempotente. Casos ambiguos, sin aceptación verificable o identidad se registran para conciliación; no inventa números ni fechas.
- Refactor del mismo constructor de snapshot para aceptación nueva e histórica. CI y staging pendientes; producción deshabilitada por defecto.

## [1.28.0] - 2026-11-23 · DH-20261123-OPS-AUTOSAVE-434

- MINOR candidato: Outbox transaccional pricing.quote.accepted.v1 solo tras aceptación definitiva del cliente, opción A/B identificada desde la propia BD y snapshot comercial completo; aprobación de margen o reintentos no crean aceptación.
- Pricing recibe y persiste solicitudes de servicios no cotizados desde Operations en Redis, expone bandeja autorizada y decisiones idempotentes con versión que regresan a Operations vía Outbox.
- No modifica costos/ventas/márgenes/QUO original automáticamente. Pruebas compilación .NET y flujo multiselección aprobadas.
- CI Validate Average Import Recovery BLOQUEADO: deriva preexistente EF en RateRequest y DynamicsQuoteSyncJob; diagnóstico registra diferencias sin permitir merge. No introducir migración masiva destructiva.
- Pricing 1.27.1 → 1.28.0; release global Web/System 1.122.0; operaciones 0.19.0 y CRM 1.44.0.
- PR borrador develop, sin despliegue o aprobación de master.

## [1.27.1] - 2026-11-23 (DH-20261123-EMAIL-BRAND-433 · correo de devolución con identidad Castro Fallas)

- PATCH: unifica correo HTML de devoluciones de Pricing con el rojo corporativo #A80E18 de Notifications e incluye el logo blanco CID embebido por Notifications.
- Mantiene información, motivo, URL segura y conservación del UUID interno fuera del contenido visible.
- Añade prueba de colores y logotipo para evitar regresión de branding. Global 1.121.1; CI/staging pendientes.

## [1.27.0] - 2026-11-23 (DH-20261123-EMAIL-TEMPLATES-432 · Apertura: agente y naviera)

- MINOR: aviso de QUO aceptada dirigido a Aperturas incluye agente y naviera desde RateHeader de la cotización aceptada, sin mezclar alternativas A/B.
- Se guarda agente y naviera en el payload de Outbox y se muestran valores explícitos cuando falta confirmar datos o no aplica la naviera.
- Conserva PDF, anexos, destinatarios, IDTRA, idempotencia, auditoría y API REST/Redis Streams existentes.
- Agrega pruebas para transporte marítimo, terrestre y multimodal. Global 1.121.0; CI y staging pendientes; producción no autorizada.

## [1.26.26] - 2026-11-22 · DH-20261122-PRICING-RETURN-EMAIL-409

- PATCH: correo de devolución de tarifa estructurado en HTML compatible con Outlook; asunto y cuerpo sin UUID visible, con cliente, ruta, modalidad y motivo destacados. CTA a «Corregir y reenviar solicitud» con UUID solo dentro de la URL técnica. Motivo, cliente y ejecutivo codificados contra HTML injection.
- Notificación interna continúa en texto legible con el motivo, sin UUID visible. URLs de portal configuradas por ambiente: staging/production. Si URL no es HTTPS válido, se muestran instrucciones sin enlace.
- Contratos REST, SignalR, Redis Outbox/Inbox, persistencia, bitácora y reenvíos sin nuevas solicitudes permanecen compatibles. Tests de estructura, no filtración visible de UUID, encoding y fallback de enlaces.
- Release global 1.116.1, Pricing 1.26.25 → 1.26.26, coordinado con DholeSystem/DholeWeb 1.116.0 → 1.116.1. Validaciones CI y staging antes de master.

## [1.26.25] - 2026-11-22 · DH-20261122-PRICING-RETURN-407

- PATCH: los correos automáticos de devolución identifican explícitamente la solicitud original mediante su ID persistente y detallan el motivo de Pricing y la acción de corregir/reenviar.
- Cobertura del historial completo de devoluciones y reenvío con el mismo ID, conservando actor y fecha. Continúa el contrato REST existente, estado Returned/Open, notificaciones System/Email y Redis Outbox/Inbox.
- Versión global 1.115.1, coordinada con DholeWeb 1.115.1 y DholeSystem 1.115.1. CI, staging y validaciones obligatorios antes de master.

## [1.26.24] - 2026-11-21 · DH-20261121-PRICING-VGM-FCL-FINAL-397 (candidate develop)

- PATCH coordinado de metadata de versión con System/Web 1.110.5. La validación final del wizard salva VGM Miami y Freight terrestre FCL después de reglas de Incoterm; sin cambios REST ni de precios históricos.

## [1.26.23] - 2026-11-21 · DH-20261121-PRICING-MISSING-LINES-396 (candidate develop)

- PATCH de metadatos para release global 1.110.4. Sin cambios de contrato REST ni recálculos de tarifas históricas: la recuperación VGM Miami y Freight terrestre FCL se realiza en la serialización del wizard Web.
- Entrega coordinada System/Web 1.110.4; validaciones de build, changelog, manifiesto y staging obligatorias.

## [1.26.22] - 2026-11-21 · DH-20261121-PRICING-FINAL-POLISH-395 (candidate develop)

- PATCH coordinado: alinear metadata y versión de Pricing API con Web 1.110.3 y System 1.110.3, sin modificar contratos REST, cálculos del backend ni datos guardados.
- Web conserva VGM Miami, separa Bunker/Freight FCL Panamá y permite editar el tránsito LTL. CI y staging deben aprobar antes de promover.

## [1.26.21] - 2026-11-21 · DH-20261121-PRICING-LAST-THREE-FIXES-394 (candidate develop)

- PATCH: El endpoint wizard-bundle reconoce los cargos de transporte terrestre LTL Panamá → Costa Rica cuando el POL comercial es Colón Free Zone y el POE comercial está en Costa Rica; relaciona el POE físico por nombre exacto de catálogo y conserva agente, servicios, Incoterm y POD.
- Incluye Flete terrestre, Bunker, Gastos y Custodia + Marchamo, con reglas WeightKg y tramos de costo/venta cero válidos; sin reconfigurar ni modificar costos maestros.
- DholeWeb 1.110.2 y DholeSystem 1.110.2; build, tests, staging pendientes; sin promoción hasta comprobación.

## [1.26.20] - 2026-11-21 · DH-20261121-PRICING-TRANCHE-MIAMI-PANAMA-393 (candidato develop)

- PATCH: al crear o modificar una QUO, los cargos Fixed con PricingRulesJson conservan los importes negociados y su base de cobro resuelta por tramos (peso, bultos, contenedor o días); no se sustituyen por el monto base cero del catálogo.
- PATCH: Miami LCL resuelve el plan comercial A/B/C/D/NVOCC-A/NVOCC-B/LITTLE sobre CFT físico y equivalente total por peso, mínimo comercial, SED, FAK y seguro; respeta el cotizador_miami.html, incluyendo D a USD 2,92/CFT y mínimo USD 292.
- Compatibilidad de endpoints REST y SignalR; cotizaciones previas no se reprecian automáticamente. CI y staging pendientes. Sin despliegue productivo autorizado.
- Release coordinado con DholeWeb 1.110.1; versión global Dhole 1.110.1.

## [1.26.19] - 2026-11-21 · DH-20261121-WIZARD-COSTS-390 (candidato develop)

- PATCH: /api/pricing/costs/wizard-bundle conserva plantillas Variable 0/0 editables (Recolecta, Entrega) sin precios inventados.
- PATCH: un tramo explícitamente coincidente cuyo costo/venta es 0/0 sigue siendo aplicable (Gastos Panamá en el rango 1-500 kg); un tramo ausente nunca se convierte en cero.
- Tests unitarios cubren tramos cero, importes por peso, exclusión de Fixed/Optional sin tarifa y catálogo inmutable. Contrato REST y SignalR sin cambios incompatibles.
- Release conjunto DholeWeb 1.109.2, DholeSystem 1.109.2; CI, staging y promoción a master pendientes; producción sin autorización de despliegue.

## [1.26.18] - 2026-11-21 · DH-20261121-WIZARD-BUNDLE-ONLY-386

- PATCH coordinado con DholeWeb 1.108.19: el contrato vigente GET /api/pricing/costs/wizard-bundle sigue entregando data.catalog y data.applicable, incluyendo el Freight terrestre que corresponde al contexto solicitado.
- Documentación del contrato autoritativo para creación y actualización explícita: solo data.applicable puede originar nuevos cargos; los RateDetails persistidos siguen siendo históricos e inmutables sin instrucción del operador.
- REST, SignalR y datos de catálogo sin cambios incompatibles. Validación CI, compilación y staging pendientes; producción no autorizada.

## [1.26.17] - 2026-11-21 · DH-20261121-PRICING-EDIT-TIERS-LAND-385

- PATCH: comprueba en pruebas la proyección real del wizard para 40HC y 28000 kg en las reglas de costos por tramos, preservando los montos de catálogo sin alterarlos.
- PATCH: mantiene /api/pricing/costs/wizard-bundle, SignalR, contratos y snapshot RateDetails sin modificaciones incompatibles. El frontend debe proporcionar las dimensiones del contexto.
- Release coordinado DholeWeb/DholeSystem 1.108.18. Validación CI, staging y smoke pendiente; producción no autorizada.

## [1.26.16] - 2026-11-21 · DH-20261121-PRICING-P7-RESTORE-384

- PATCH: ningún cargo Fixed/Variable/Optional de agente o naviera configurados puede aplicar si la consulta contextual carece de proveedor seleccionado; evita cargos WWL en rutas MSC.
- PATCH: prueba de filtrado de proveedor del mismo predicado usado por wizard-bundle; APIs REST y datos persistidos conservados.

## [1.26.15] - 2026-11-21 · DH-20261121-PRICING-P7-EDIT-SAFETY-383
- Wizard-bundle applicable never emits raw tiered 0/0 when cargo dimension is absent; catalog retains the original master pricing rules.
- Unconfigured zero/zero templates are not proposed as automatic quotation charges. No changes to persisted RateDetails.

## [1.26.14] - 2026-11-21 · DH-20261121-PRICING-P7-SNAPSHOT-TIERS-382

- PATCH: /costs/wizard-bundle acepta weightKg, packages, containerTypeId y storageDays; resuelve los importes por tramo para Applicable sin alterar Catalog ni las RateDetails guardadas.
- PATCH: no devuelve cero ficticio cuando un tramo no coincide; incluye cálculos por contenedor, rango de peso/bultos, por kilogramo y días extra sobre los incluidos.
- Compatibilidad REST: parámetros opcionales, petición antigua y pricingRulesJson se mantienen.
- Pruebas de proyección de 40HC, peso por kg, bultos, días extra, tramo no coincidente y catálogo inmutable.
- Release coordinado DholeWeb/DholeSystem 1.108.15; DholePricingService 1.26.14; sin cambios DB/realtime.

## [1.26.13] - 2026-11-21 (DH-20261121-PRICING-P7-EDIT-380 · costos del wizard con una respuesta y edición conservadora)

- PATCH: mantiene /api/pricing/costs/wizard-bundle como única respuesta con catálogo activo y cargos aplicables por ruta/Incoterm/servicios, sin eliminar REST /select.
- Alinea los metadatos y la validación de release del endpoint unificado ya implementado en develop.
- No se modifican tarifas ni importes persistidos durante una consulta de costos. Integración con DholeWeb 1.108.13; pruebas de compilación, contrato, staging y CI pendientes.

## [1.26.12] - 2026-11-21 (DH-20261121-INCOTERM-AUTO-COST-377 · source FCL no autoriza cargo oculto)

- PATCH: CreateRate ya no añade automáticamente flete internacional desde SourceImportFclRateId cuando Pantalla 7 no envió un detalle Freight seleccionado. Una referencia de tarifa importada puede informar origen y costo del proveedor, pero no implica contratar el flete por parte del cliente (FOB exportación y demás responsabilidades Incoterm).
- Cuando el Freight esté explícitamente incluido, se conserva el flujo de cargo, precio/venta y vínculo con la importación. Las tarifas históricas, PUT de modificación y SourceImportFclRateId existentes no se migran ni pierden datos.
- Añade política unitaria para prevenir inclusión accidental de costos en backend. REST y SignalR compatibles.
- DholePricingService 1.26.11 → 1.26.12, versión global 1.108.10 (Web/System 1.108.10). Solo develop/staging tras CI, sin autorización master/producción.

## [1.26.11] - 2026-11-21 (DH-20261121-INCOTERMS-EDIT-P0-374 · protección de detalles existentes)

- PATCH P0: ediciones con `ReplaceExtraDetails=true` rechazan la omisión de cualquier `RateDetail.Id` persistido que no se haya eliminado de forma explícita; no hay eliminación implícita por snapshot incompleto.
- Un Incoterm (incluidos CIF/CIP/CFR/DDP) no puede eliminar automáticamente el flete existente, ni un cambio de equipo/navegación debe borrar fletes históricos sin `RemovedExtraDetailIds` explícitos.
- Deshabilita la resincronización automática de costos de catálogo durante la edición normal, manteniéndola en creación. `ExpectedRevisionNumber` y auditoría existente permanecen vigentes.
- No se cambia el contrato REST ni la infraestructura realtime. DholePricingService 1.26.10 → 1.26.11, ecosistema 1.108.7, staging/develop solamente. Fases 2–5 de modificación siguen pendientes de aceptación y pruebas.

## [1.26.10] - 2026-11-21 (DH-20261121-P7-COST-BUNDLE-372 · catálogo y costos por contexto en una respuesta)

- PATCH: nuevo GET /api/pricing/costs/wizard-bundle con permiso pricing.workspace; devuelve Catalog y Applicable ordenados y con CostId/relaciones completas desde un único snapshot activo.
- Una consulta al repositorio de costos (o catálogo en caché) y una hidratación de relaciones; mismo filtrado estricto de naviera, agente, POL/POE/POD, servicio, Incoterm y modalidad que el /select existente. Respeta el POE real de tarifas importadas de Panamá.
- Endpoint /select, cálculos comerciales, contratos persistidos, SignalR y outbox/inbox no cambian. Versión DholePricingService 1.26.9 → 1.26.10, ecosistema 1.108.5; únicamente develop y staging, producción no autorizada.
- Compilación, pruebas unitarias y smoke autenticado P6→P7 aún requieren validación de CI/staging.

## [1.26.9] - 2026-11-20 (DH-20261120-PRICING-EXPIRED-MASTER-361 · promote expired-quote authorization fix to master)

- PATCH: role-specific expiry edit policy already present and CI/staging-validated on develop from release 354. Coordinate production hotfix without overwriting unrelated later commits. Pricing/Superadmin do not require approval; sellers retain Roy/José Pablo request.
- DholePricingService 1.26.8 → 1.26.9, ecosystem 1.106.18; behavior already staged and tested. REST/SignalR unchanged, no database migration. Master promotion explicitly requested.

## [1.26.8] - 2026-11-20 (DH-20261120-PRICING-INLAND-STEP67-357 · coordinación de cargos e inland pantallas 6–7)

- PATCH coordinado con DholeWeb 1.106.15: mantiene el contrato REST de costos y recargos existente, los CostIds y la selección de alternativas Merchant/Carrier; la corrección de interfaz ocurre en DholeWeb.
- Incrementa los metadatos del servicio para el batch de release. No hay cambios de base de datos, endpoints, validación ni procesamiento realtime.
- Compilación, pruebas, integración a develop y staging pendientes; producción no autorizada.

## [1.26.6] - 2026-11-20 (DH-20261120-EXPIRED-ROLE-354 · autorización solo para vendedores)

- PATCH: Pricing y Superadmin editan tarifas vencidas sin autorización de jefatura; vendedores mantienen solicitud a Roy/José Pablo.
- Alinea la consulta de estado, elegibilidad y PUT con el mismo criterio de roles/scopes servidor. Conserva revisión, historial, SignalR/Outbox y bloqueo de cerradas/canceladas.
- Tests de roles y de expiración Costa Rica. Pricing 1.26.5 → 1.26.6, ecosistema 1.106.10 → 1.106.11. CI/staging pendientes, producción no autorizada.

## [1.26.5] - 2026-11-20 (DH-20261120-PRICING-VAT-TOTAL-353 · IVA agregado en USD/CRC con códigos de Config)

- PATCH: RateDto.TotalTaxUsd/TotalTaxCrc reconoce la moneda real desde CurrencyName cuando CurrencyCode es un identificador opaco de Config (CUR-2026-001, etc.), con la misma resolución del PDF comercial.
- Agrega importes gravados por detalle comercial persistido, conserva cargos exentos y los totales con IVA (TotalSaleWithTaxUsd/Crc), sin cambiar la utilidad ni el margen previo a impuestos.
- Prueba de regresión de tarifa con Carrusel USD 305 + IVA 13 % (USD 39,65), códigos de moneda internos y cargo no gravado. Release global Web/System 1.106.10; REST/SignalR compatibles, CI/staging pendientes y producción no autorizada.

## [1.26.4] - 2026-11-20 (DH-20261120-INCOTERM-IMPORT-350 · perspectiva importación/exportación por cliente)

- PATCH: el guardado de ediciones decide si corresponde omitir flete según Import/Export y el Incoterm ICC desde la perspectiva real del cliente, sin tratar al importador costarricense como exportador.
- Las cotizaciones China → Costa Rica con CIF/CFR/DAP/DDP mantienen cargos de importación sin inventar flete del comprador; EXW/FOB permiten cotizar transporte del comprador. En exportación se conserva el criterio contrario. Fletes explícitamente contratados se conservan.
- Pruebas de regresión Import/Export/TransitDomestic con códigos Incoterm opacos de Config. Pricing 1.26.3 → 1.26.4; ecosistema 1.106.6 → 1.106.7, coordinado con Web/System. REST, SignalR y datos persistidos compatibles; CI y staging pendientes, producción no autorizada.

## [1.26.3] - 2026-11-20 (DH-20261120-INCOTERM-QUOTED-FREIGHT-344 · flete explícito para todos los Incoterms)

- PATCH: la creación LTL/LCL/FTL/aérea permite cotizar el flete internacional contratado con cualquier Incoterm (incluido CPT), sin exigir contenedores FCL.
- Creación/edición FCL mantienen la validación por equipos cuando se incluye flete explícito; las cotizaciones sólo con gastos de destino o aduana no requieren flete inexistente.
- La edición conserva los rubros Freight seleccionados en CPT/CIF/CFR/CIP/DAP/DPU/DDP; la exclusión histórica sigue funcionando al reemplazar expresamente por un snapshot sin flete.
- Cobertura regresiva del LTL CPT Colón–Managua, modos consolidados, FCL sin flete y distribución FCL inválida.
- Pricing 1.26.2 → 1.26.3; ecosistema 1.106.1 → 1.106.2. Sin migración ni alteración REST/SignalR. CI y staging pendientes; producción no autorizada.

## [1.26.2] - 2026-11-20 (DH-20261120-EXPIRED-APPROVAL-SELLER-ACCESS-312 · enlace de aprobación compatible con vendedor)

- PATCH: las solicitudes de autorización para actualizar tarifas vencidas notifican al dashboard general /home?expiredApprovals=1, visible para José Pablo sin acceso a Pricing. Conserva autorización por identidad Auth, auditoría, REST, SignalR y Email.
- Pricing 1.26.1 → 1.26.2, ecosistema Dhole 1.104.3 → 1.104.4; no otorga permisos extra a vendedores.

## [1.26.1] - 2026-11-20 (DH-20261120-EXPIRED-RATE-OUTBOX-HOTFIX · correlación de notificaciones de autorización)

- PATCH: el identificador idempotente del Outbox de autorizaciones para actualizar tarifas vencidas era mayor que el límite PostgreSQL correlation_id varchar(100); ahora se genera una clave determinística corta por solicitud/destinatario/canal/decisión. Evita fallos 22001 al registrar la solicitud y conserva SignalR, Email y auditoría.
- Pricing 1.26.0 → 1.26.1, DholeWeb/DholeSystem 1.104.0 → 1.104.1; otros 14 componentes sin cambios. CI/staging antes de master.

## [1.26.0] - 2026-11-20 (DH-20261120-EXPIRED-RATE-APPROVAL-301 · autorización de actualización de tarifas vencidas)

- MINOR: solicitud y autorización explícitas por jefatura para actualizar tarifas vencidas, vinculadas a tarifa y revisión; motivo de vencimiento obligatorio, autorización/rechazo por Roy o José Pablo, trazabilidad completa y bloqueo server-side del PUT sin autorización.
- Migración aditiva ExpiredRateUpdateApprovals; eventos System y Email en Notifications Outbox transaccional con idempotencia y distribución SignalR existente; notificación al solicitante después de la decisión.
- Pricing 1.25.4 → 1.26.0, ecosistema Dhole 1.104.0. Compatibilidad REST existente, CI y staging obligatorios antes de producción.

## [1.25.4] - 2026-11-19 (DH-20261119-SELLER-DASHBOARD-PARITY-295 · supervisión de cartera comercial equivalente)

- PATCH: cuando el supervisor selecciona sellerUserId, el endpoint /api/pricing/seller-rates/dashboard usa exactamente la misma proyección publicada que /seller-rates del vendedor, incluyendo solicitudes vinculadas, recibos, asignaciones directas, alternativas de QUO y revisiones publicadas.
- Conserva el modo global sin filtro, los permisos de SuperUsuario/view-all, el aislamiento del endpoint /seller-rates y los importes comerciales sin costos internos. No suplanta la sesión ni autoriza decisiones ajenas.
- Pricing 1.25.3 → 1.25.4; ecosistema Web/System 1.103.17 → 1.103.18. Sin migraciones, cambios de eventos SignalR u otros 14 servicios. Pruebas y staging antes de master.

## [1.25.3] - 2026-11-19 (DH-20261119-PRICING-EXPIRY-1D-SYSTEM-291 · aviso al vendedor 1 día antes del vencimiento)

- PATCH: notificación interna (System, SignalR) al vendedor asignado a las 09:00 de Costa Rica el día anterior a ValidTo, con QUO, cliente, fecha y enlace directo. Se conserva el correo y los avisos de 5d/3d/1d/6h existentes.
- Resolución segura del usuario desde Auth o el propietario validado de la solicitud. Sin avisos para Castro Fallas ni cotizaciones finalizadas; sin duplicados aun si ya se envió el correo.
- Migración aditiva de marcador 1d-system, outbox transaccional e idempotencia por revisión. Pricing 1.25.2→1.25.3; ecosistema 1.103.11→1.103.12. CI y staging antes de producción.

## [1.25.2] - 2026-11-19 (DH-20261119-PRICING-LTL-DDP-FREIGHT-284 · DDP terrestre con flete explícito)

- PATCH: permite flete internacional explícito en cotizaciones terrestres LTL/FTL con Incoterm DDP; no compara CBM con cantidades de contenedores. Corrige Pricing.RateInvalidFreightDistribution al crear LTL de San José a Ciudad de Guatemala (33.33 CBM).
- Creación y edición usan la misma regla. Se mantiene exclusión histórica de CIF/FCL y control de distribución de FCL; sin migración, cambios de contrato REST, ni modificaciones a realtime.
- DholePricingService 1.25.1 → 1.25.2; ecosistema 1.103.7 → 1.103.8. Validaciones CI/staging obligatorias antes de producción.

## [1.25.1] - 2026-11-19 (DH-20261119-PRICING-RETURN-PROMOTION-272 · promover devolución de solicitudes a producción)
 
- PATCH de versión coordinado 1.25.1, ecosistema 1.103.0. Se promueve a master la funcionalidad de devolución de solicitudes con motivo obligatorio, notificaciones por sistema/correo, historial y corrección/reenvío, validada en staging desde Pricing 1.25.0.
- Sin cambios de esquema: el estado Returned usa el texto existente, el historial se conserva en payload_json y el evento se envía por outbox.
- Validación obligatoria de compilación, pruebas y gates antes de promover a producción. Contiene la misma funcionalidad que develop 1.25.0.
 
## [1.25.0] - 2026-11-19 (Devolución de solicitudes de Ventas para corrección)

- MINOR DH-20261119-PRICING-RETURN-REQUEST-271: Pricing puede devolver solicitudes abiertas sin tarifa vinculada, con motivo obligatorio (10–1000 caracteres), validación de autorización y reserva vigente.
- Nuevo estado Returned y motivo/historial preservados en payload_json; sin migración. El vendedor puede corregir y reenviar la misma solicitud, restableciendo el SLA y notificando a Pricing.
- Notificación individual al vendedor por sistema/SignalR y correo mediante outbox persistente. Contratos REST existentes conservados; pruebas unitarias de devolución y reenvío.
- DholePricingService 1.24.9→1.25.0; ecosistema 1.100.0→1.101.0. Staging/CI obligatorios antes de master.

## [1.24.9] - 2026-11-18 (Fix 500 guardando QUO con múltiples IDTRA)

- PATCH DH-20261118-RATE-REVISION-IDTRA-232: corregida causa confirmada por SQLSTATE 22001. El historial RateRevisions.IdtraNumber estaba limitado a varchar(100), mientras RateHeaders.idtra_number permite 2000. Una revisión con múltiples IDTRA (366 caracteres en caso QUO-00000-000552) fallaba al guardar.
- Migración segura 20261118231500_ExpandRateRevisionIdtraNumber: ampliar la columna histórica a varchar(2000), sin modificar registros, ni truncar datos, ni cambiar identificadores. Down protege contra reducción con datos largos.
- Pruebas de regresión sobre mapping EF, equivalencia de máximos e integridad de IDTRA largos. REST, realtime, scopes y auditoría conservados.
- Pricing 1.24.8→1.24.9; ecosistema 1.87.2→1.87.3. Staging y CI antes de master.

## [1.24.8] - 2026-11-18 (Pricing: corregir guardado 500 por fechas sin UTC)

- PATCH DH-20261118-PRICING-SAVE-500-230: crear y editar tarifas convierte fechas comerciales YYYY-MM-DD a medianoche UTC antes de persistir en PostgreSQL timestamptz; conserva el día comercial sin desplazamientos por zona horaria.
- Regresiones para entrada JSON sin offset, DateTime local y UTC. No requiere migraciones; contratos REST, scopes, auditoría y Outbox/SignalR sin cambios.
- Pricing 1.24.7 → 1.24.8, ecosistema 1.86.1 → 1.86.2. CI y staging obligatorios antes de master; no se autoriza despliegue productivo.

## [1.24.7] - 2026-11-18 (Release coordinado: peso unitario LCL/LTL)

- PATCH DH-20261118-CARGO-WEIGHT-PER-UNIT-229: versión coordinada con DholeWeb 1.82.1. Los consumidores convierten peso por unidad × cantidad en peso total por línea antes de invocar Pricing. Se conserva el contrato REST y la semántica existente del peso agregado en cargoLines[].weightKg y totalWeightKg, sin migraciones ni alteraciones en el cálculo backend.
- Ecosistema 1.86.0 → 1.86.1. Pruebas y validación staging pendientes. Sin autorización de producción.

## [1.24.6] - 2026-11-18 (EXW LCL propio: preservar costo manual del catálogo fijo)

- PATCH DH-20261118-EXW-LCL-PICKUP-ROUNDTRIP-227: si el costo de recolecta EXW fijo está marcado explícitamente como autorizado por Pricing, conservar costo manual solicitado incluso al crear el RateDetail. Resto de fijos mantiene costo maestro; sin cambios de API, scopes, auditoría ni SignalR.
- Las líneas con CostId nulo ya conservan monto por contrato; se incorpora regresión unitaria para precio EXW autorizado, fijo ordinario y detalle existente con moneda distinta.
- Release conjunto Web 1.81.2 y DholeSystem/ecosistema 1.85.2; Pricing 1.24.5 → 1.24.6. CI, staging y smoke autenticado pendiente.

## [1.24.5] - 2026-11-18 (Pricing: compatibilidad de recolecta EXW / LCL propio)

- PATCH DH-20261118-PRICING-EXW-PICKUP-226: release coordinado con DholeWeb 1.81.1. Se mantiene el contrato de RateDetails para rubros manuales de recolección, costo y venta, sin alterar REST, scopes, AuditLogs ni SignalR.
- No se modifica lógica del servidor ni base de datos; el cambio funcional está en la persistencia y reconstrucción del wizard Web. Versión de Pricing sincronizada para la liberación conjunta.
- DholePricingService 1.24.4 → 1.24.5; DholeWeb 1.81.0 → 1.81.1; ecosistema 1.85.0 → 1.85.1. CI/staging pendientes; producción sin autorización.

## [1.24.4] - 2026-11-18 (Pricing: flete DDP exportación terrestre LTL/FTL)

- PATCH DH-20261118-DDP-EXPORT-FREIGHT-225: corregir el filtrado de flete internacional por Incoterm para distinguir exportador/importador. DDP en exportación y EXW en importación conservan flete cuando el servicio internacional está contratado.
- La pantalla de proveedor ya no oculta ni borra costo/venta o líneas de Freight para DDP exportación; mantiene la protección contra reinicios transitorios durante carga de catálogos. Importación DDP continúa sin cargar automáticamente el flete al importador; doméstico permite tramos contratados.
- Regresiones de tipos de operación y flujo de cotización; sin migraciones, nuevos scopes ni cambios de contrato REST o eventos SignalR.
- DholeWeb 1.80.2 → 1.80.3; DholePricingService 1.24.3 → 1.24.4; ecosistema 1.84.2 → 1.84.3. CI y staging requeridos antes de master.

## [1.24.3] - 2026-11-18 (Pricing: transacciones de reservas compatibles con Npgsql)

- PATCH DH-20261118-PRICING-LEASE-TX-222: corrige la causa real del HTTP 503. Claim, heartbeat y release-own ahora ejecutan BEGIN/COMMIT dentro de Database.CreateExecutionStrategy().ExecuteAsync.
- Evidencia de logs TraceId 0HNQ5JP78QTL4:00000009: InvalidOperationException de NpgsqlRetryingExecutionStrategy por transacción iniciada fuera de la estrategia.
- Mantiene advisory lock, concurrencia, auditoría, scopes, SignalR y compatibilidad REST. Prueba de protección de transacciones integrada al CI. Pricing 1.24.2 → 1.24.3; ecosistema 1.84.1 → 1.84.2.

## [1.24.2] - 2026-11-18 (MultiQUO: una QUO comercial, alternativas dentro)

- PATCH DH-20261118-MULTIQUO-SINGLE-221: unifica listado y dashboard por grupo comercial y selecciona una opción A/B sin reportar la otra como cotización no aceptada; permite decisiones de vendedor con validación de pertenencia y mantiene auditoría, REST, SignalR y Outbox.
- Preserva Pricing multipunto 1.24.0 y corrección de reservas 1.24.1. Pricing 1.24.1 → 1.24.2, Web 1.80.1 → 1.80.2, ecosistema 1.83.4 → 1.84.1. Requiere CI y staging antes de master.

## [1.24.0] - 2026-11-18 (Pricing: múltiples puntos y perspectiva comercial)

- MINOR DH-20261118-INLAND-MULTIPOINT-219: recolección y entrega registran múltiples paradas con tipo de carga y responsable de costos por punto. Se conservan coordenadas opcionales y soporte a solicitudes históricas de un solo punto.
- Incoterms EXW y DDP mantienen significado ICC; importación/exportación cambian la perspectiva de quién contrata/paga y tránsito doméstico permite responsable híbrido por tramo.
- API REST retrocompatible, outbox/inbox/SignalR y scopes existentes sin cambios; CI/staging pendientes, sin despliegue a producción.
- DholeWeb 1.79.2 → 1.80.0; DholePricingService 1.23.6 → 1.24.0; ecosistema 1.83.2 → 1.84.0.

## [1.23.7] - 2026-11-18 (Pricing: liberar reservas huérfanas sin reclamarlas)

- PATCH DH-20261118-PRICING-LEASE-219: nuevos endpoints de liberación de reserva propia sin claim y liberación de bloqueo ajeno solo tras 45 segundos sin heartbeat, con verificación atómica, scope pricing.rate.update y trazabilidad estructurada.
- Bloqueos activos continúan protegidos, sin cambios de estado Trabajando, contratos existentes, outbox ni SignalR. Pruebas de frescura, expiración, propiedad y no modificación de solicitudes completadas.
- Pricing 1.23.6 → 1.23.7; Web 1.79.2 → 1.79.3; System/ecosistema 1.83.2 → 1.83.3. CI y staging previos a promoción.

## [1.23.6] - 2026-11-18 (Pricing: una sola reserva activa por operador)

- PATCH DH-20261118-PRICING-LEASE-218: claim y heartbeat serializan por actor y limpian únicamente las otras reservas del mismo usuario; no liberan trabajo de terceros. Auditoría estructurada de reservas liberadas y pruebas de aislamiento.
- Sin cambios de scopes, REST, SignalR, workflows ni estado Trabajando. Revisión de staging previa a promoción.
- Pricing 1.23.5 → 1.23.6; Web 1.79.1 → 1.79.2; ecosistema 1.83.1 → 1.83.2.

## [1.23.5] - 2026-11-18 (MultiQUO: conservar 672-A/B, nunca 672/673 comerciales)

- PATCH DH-20261118-MULTIQUO-IDENTITY-217: una sola reserva transaccional de consecutivo por grupo FCL; RateCode único por opción con sufijos A/B, mientras QuoNumber es siempre el identificador comercial. La selección exclusiva ya no elimina el sufijo de la alternativa aceptada.
- Migración idempotente de grupos existentes: restaura QuoNumber y alternative_quote originales desde base_quote + suffix sin modificar RateCode, importes ni referencias históricas; amplía únicamente el formato técnico permitido en RateCode.
- Listados y búsqueda dejan de usar el consecutivo técnico de subQUO como número comercial. Se conservan auditoría, permisos, eventos Outbox/SignalR y PDFs agrupados.
- DholePricingService 1.23.3/1.23.4 → 1.23.5; DholeWeb 1.78.0/1.78.1 → 1.78.2; ecosistema 1.82.0/1.82.1 → 1.83.1. CI + staging obligatorios antes de master; sin autorización de despliegue productivo.

## [1.23.4] - 2026-11-18 (Solicitudes: impedir reservas fantasma después de cerrar)

- PATCH DH-20261118-PRICING-LEASE-214: el claim atómico rechaza tokens liberados que intentan retomar automáticamente el bloqueo; recuperación manual propia autorizada.
- Scopes, auditoría, contratos REST, SignalR y estado «Trabajando» preservados. Tests de tokens y exclusividad.
- Pricing 1.23.3 → 1.23.4; Web 1.77.2 → 1.77.3; System 1.81.1 → 1.81.3. CI/staging pendientes.

## [1.23.3] - 2026-11-18 (Cotizaciones aceptadas: solo Pricing modifica)

- PATCH DH-20261118-SELLER-ACCEPTED-213: GET modification-source y POST modification-requests bloquean con HTTP 409/Pricing.SellerModificationRequiresPricing solicitudes de vendedores sobre cotizaciones aceptadas o aceptadas anteriormente, incluso tras iniciar una nueva revisión.
- La validación usa el estado y AcceptedAtUtc persistidos. La autorización pricing.rate-request.create del vendedor no habilita modificar tarifas aceptadas; Pricing conserva su ruta de modificación bajo pricing.rate.update.
- Pruebas de regresión para estados aceptados, revisiones de Pricing y cotizaciones no aceptadas. Se conservan auditoría, outbox/SignalR, API de edición de Pricing y esquema. Pricing 1.23.2 → 1.23.3, Web 1.77.1 → 1.77.2, ecosistema 1.81.1 → 1.81.2. CI/staging antes de master.

## [1.23.2] - 2026-11-17 (Solicitudes de tarifas: propietario vendedor CRM)

- PATCH DH-20261117-CRM-RATE-OWNER-PROD-205: las solicitudes creadas por otro usuario conservan el usuario creador en auditoría y se asignan al vendedor responsable de la cuenta/prospecto según CRM, verificado por el backend. GET/PUT /mine sigue validando propietario.
- El wizard de solicitud delegada toma executiveUserId desde CRM y registra el observador de cambios al montar el componente, después de inicializar el formulario (evita ReferenceError de TDZ en producción).
- Se conservan API REST, outbox/SignalR, vendedor institucional Castro Fallas y credenciales técnicas del API Manager. Requiere validaciones de CI, staging y publicación coordinada de Pricing + Web.
- DholePricingService 1.23.1 → 1.23.2; ecosistema 1.73.2/1.74.0 → 1.74.1.

## [1.23.1] - 2026-11-17 (Pricing: cancelar solo cotizaciones aceptadas)

- PATCH DH-20261117-SELLER-CANCEL-ACCEPTED-203: el endpoint de estado del vendedor rechaza con HTTP 409 / Pricing.SellerCancellationRequiresAcceptance las cancelaciones cuando la QUO no está en estado AcceptedByClient. Reintentos de una QUO ya cancelada siguen siendo idempotentes.
- La entidad RateHeader solo permite AcceptedByClient → Cancelled; se eliminan Sent/RequestedByClient/Expired → Cancelled. El motivo obligatorio, ClosedReason/ClosedBy/ClosedAtUtc, auditoría, y eventos Outbox/SignalR se mantienen.
- Regresiones negativas de estados no aceptados y cancelación válida de aceptadas. Pricing 1.23.0 → 1.23.1; ecosistema 1.72.0 → 1.73.2. CI y staging pendientes.

## [1.23.0] - 2026-11-17 (Vendedores: cancelación comercial)

- MINOR DH-20261117-SELLER-CANCEL-202: `PATCH /api/pricing/seller-rates/{rateId}/status` admite `Cancelled` con motivo obligatorio de hasta 1000 caracteres y validación de propiedad del vendedor.
- Se habilita la transición Sent/RequestedByClient/Expired/AcceptedByClient → Cancelled. Persistencia de ClosedReason/ClosedBy/ClosedAtUtc, evento de dominio y auditoría existentes. Respuesta idempotente al reintentar sin notificación adicional.
- Pricing 1.22.5 → 1.23.0; ecosistema 1.70.6 → 1.72.0; CI/staging pendientes y sin autorización de despliegue productivo.

## [1.22.5] - 2026-11-17 (LCL propio: persistir Seguro de carga y Manejos)

- PATCH DH-20261117-OWN-LCL-INSURANCE-196: impedir actualizaciones LCL propias que borren involuntariamente Seguro de carga o Manejos ya persistidos; la eliminación explícita se mantiene habilitada.
- Validaciones de omisión involuntaria, exclusión expresa y compatibilidad de LCL Coloader. Pricing 1.22.3 → 1.22.5; Web 1.67.5; ecosistema 1.70.6; CI/staging pendientes y sin autorización de despliegue productivo.

## [1.22.4] - 2026-11-17 (MultiQUO: 672-A/B reales y PDF único en correos)

- PATCH DH-20261117-MULTIQUO-VISIBLE-GROUP-PDF-195: la consulta de tarifas muestra cada opción FCL con su identificador comercial 672-A y 672-B; el consecutivo técnico 673 nunca reemplaza la identidad comercial en dashboard. Los huérfanos duplicados se excluyen sin borrar historial.
- Descarga PDF, correos de envío comercial y cierre de solicitudes del vendedor utilizan el mismo generador agrupado. Emite un PDF completo con todas las opciones y evita enviarlo si alguna sigue pendiente de aprobación.
- Clave de idempotencia de Outbox compartida para correos de alternativas antes de selección; selección definitiva y aceptación del cliente siguen siendo exclusivas. Pricing 1.22.3 → 1.22.4; Web 1.67.3 → 1.67.4; ecosistema 1.70.4 → 1.70.5. Pruebas/CI/staging obligatorios antes de promoción.

## [1.22.3] - 2026-11-17 (MultiQUO: aprobación grupal, PDF y numeración comercial)

- PATCH DH-20261117-MULTIQUO-APPROVAL-PDF-194: aprobación del margen de todas las alternativas FCL de una misma QUO en una transacción de Pricing (auditoría/outbox), con una sola notificación y un solo cierre de solicitud vinculado al grupo.
- Se conserva la elección comercial exclusiva de una sub-QUO definitiva; no se aceptan automáticamente todas las rutas por el cliente.
- El listado agrupado deja de mostrar copias huérfanas cuyo número comercial pertenece a una alternativa existente; no se elimina ningún registro, y queda pendiente conciliar duplicados históricos con la base real.
- PDF multiQUO disponible tras resolver las aprobaciones del grupo. Pricing 1.22.2 → 1.22.3; ecosistema 1.70.3 → 1.70.4. CI/staging pendientes, sin despliegue autorizado.

## [1.22.2] - 2026-11-16 (Volumen por QUO en consolidados LCL propios)

- PATCH DH-20261116-OWN-LCL-QUO-CBM-172: GET /api/pricing/own-lcl-consolidations/{id}/quotes informa CBM físicos y CBM cobrables por cotización explícitamente vinculada; conserva mínimos LCL y el cálculo sin mínimo artificial de Miami.
- No cambia precios, costos, capacidad asignada, permisos ni escritura de QUOs. DholePricingService 1.22.1 → 1.22.2, DholeWeb 1.62.4 → 1.62.5, ecosistema 1.63.6 → 1.63.7; CI, compilación y staging obligatorios antes de master.

## [1.22.1] - 2026-11-16 (Solicitud externa con actor técnico autorizado)

- PATCH DH-20261116-API-PRICING-IDENTITY-167: valida JWT técnico exclusivo de API Manager en `POST /api/pricing/rate-requests/` y restringe el actor y el vendedor a la identidad y contrato firmados.
- Para ejecutivo institucional Castro Fallas se conserva el actor de servicio; para ejecutivo real se exige vendedor activo en Auth y se permite únicamente la delegación fijada desde el contrato.
- Impide utilizar el mismo JWT para otras rutas de Pricing, mantiene idempotencia y outbox.

## [1.21.0] - 2026-11-16 (Consolidados LCL propios: permisos independientes)

- MINOR DH-20261116-OWN-LCL-SCOPES-163: crear requiere pricing.own-lcl-consolidation.create; editar, renombrar y actualizar matriz, costos, líneas y escenarios requiere pricing.own-lcl-consolidation.update.
- Consultas protegidas por pricing.own-lcl-consolidation.view o pricing.rate.view, comprobando los mismos policies dinámicos de Auth para conservar la consulta de consolidados desde las QUOs existentes.
- Sin cambios en cálculos ni consumo de capacidad. Pricing 1.20.0 → 1.21.0; Auth 1.11.0, Web 1.61.0, Dhole global 1.62.0.

## [1.20.0] - 2026-11-16

- MINOR DH-20261116-OWN-LCL-QUOS-162: GET /api/pricing/own-lcl-consolidations/{id}/quotes consulta QUOs LCL vinculadas explícitamente al consolidado, incluyendo borradores, enviadas, aprobadas y cerradas, aun con consolidado inactivo.
- Marcadores de GUID o número legado, con precedencia del GUID para evitar asociaciones erróneas; sin escritura de cotizaciones ni cambio en capacidad aprobada.
- Pricing 1.18.2 → 1.20.0; Web 1.59.0 → 1.60.0; Dhole global 1.60.1 → 1.61.0. CI/staging requeridos antes de producción.

## [1.18.2] - 2026-11-13

- PATCH DH-20261113-PRICING-OWN-LCL-141: CFS del consolidado LCL propio se guarda y actualiza por CBM cobrable, con mínimo 1; nunca se reemplaza por 0,118 CBM físico. Costo/venta se recalculan a USD 8,00 para una unidad con precio USD 8,00/CBM.
- Cotizaciones históricas usan la proyección comercial de CBM cobrable en API, PDF y totales sin alterar las revisiones publicadas. Coloader, CFT Miami y otros cargos se mantienen independientes.
- Pricing 1.18.1 → 1.18.2; Web/ecosistema 1.51.2 → 1.52.1. Requiere CI/staging antes de master.

## [1.18.1] - 2026-11-13

- PATCH DH-20261113-PRICING-OWN-LCL-139: CFS de origen FCA/EXW usa CBM cobrable (incluido el mínimo comercial), no volumen físico. Se mantiene la base por CBM cobrable desde la matriz hacia el asistente.
- CR_HANDLING (Manejos) y CR_ZONE conservan el costo editable al guardar, consultar y calcular la cotización: se elimina la normalización silenciosa a USD 0. Solo los costos/ventas configurados en LCL propios son fuente de los cargos propios; sin modificar las tarifas coloader.
- Pricing 1.18.0 → 1.18.1; Web 1.50.0 → 1.50.1; ecosistema 1.50.1. CI y staging requeridos antes de master; sin autorización de despliegue a producción.

## [1.18.0] - 2026-11-12

- MINOR DH-20261112-PRICING-ROUTE-124: nuevo PATCH /api/pricing/rate-requests/{id}/pricing-route, exclusivo del scope de actualización de tarifas y con reserva vigente. Permite modificar únicamente POL, POE y POD; rechaza solicitudes cerradas.
- Persiste el cambio de ruta efectiva sin reescribir el formulario, Incoterm, carga, ni los servicios originales de Ventas. Conserva la ruta inicial del vendedor y el historial de ajustes de Pricing en PayloadJson, sin cambiar SLA, prioridad, estados ni los contratos REST anteriores.
- Pruebas unitarias de inmutabilidad de Ventas, historial y bloqueo de solicitudes finalizadas. PricingService 1.17.0 → 1.18.0; Web 1.44.2 → 1.45.0; ecosistema 1.44.2 → 1.45.0. CI y staging pendientes; sin despliegue a producción.

## [1.17.0] - 2026-11-12

- MINOR DH-20261112-PRICING-TARIFF-CRM-121: al aplicar un tarifario maestro a una cuenta/prospecto CRM se valida la identidad por ID y los scopes/ACL efectivos consultando GET /api/crm/pricing-client-options con el token de sesión. Nombres y ejecutivo canónicos son resueltos en el servidor (incluido Castro Fallas).
- La QUO derivada guarda ClientAccountId o ClientLeadId, conserva íntegros costos, ruta, revisión, vigencia y estado Abierta, sin alterar el maestro. El contrato de duplicación acepta nuevos IDs opcionales y mantiene compatibilidad con las llamadas REST antiguas.
- Pruebas de integración con un CRM simulado para vendedor institucional, cuenta, permisos insuficientes y discrepancias de ID. Pricing 1.16.3 → 1.17.0, Web 1.43.6 → 1.44.0 y ecosistema 1.43.8 → 1.44.0; pendiente CI, staging y producción autorizada.

## [1.16.3] - 2026-11-12

- PATCH DH-20261112-DYNAMICS-QUO-613-619-118: recuperación controlada de QUO-00000-000619 solo tras rechazo 4xx probado o conciliación administrativa explícita de la cabecera como no aplicada; nunca interpreta un 409 o no_record_id como ausencia.
- Verificación idempotente de la única línea de venta reconocida Dhole de QUO-00000-000613 contra la venta, el RateId y el encabezado existente, sin repetir POST de cabecera ni de línea.
- Pricing 1.16.2 → 1.16.3, Dynamics Connector 1.4.0 → 1.4.1, ecosistema 1.43.6. Sin cambios incompatibles REST, SignalR ni Outbox. CI, staging y consulta real de Dataverse pendientes.

## [1.16.2] - 2026-11-12

- PATCH DH-20261112-PRICING-OUTBOX-CORRELATION-115: corregido SQLSTATE 22001 por correlation_id de Outbox (varchar(100)) al reenviar notificaciones de QUO aceptadas; incidente QUO-00000-000609.
- Clave manual compacta y determinista, preservando tipo, tarifa, revisión y requestId. Normalización SHA-256 de claves largas en IntegrationEventOutboxWriter para que la correlación del registro de Outbox y el idempotencyKey del evento sean exactamente iguales; solución transversal compatible con futuros servicios de Pricing.
- Sin cambios de esquema, contratos REST, cola Redis/SignalR ni framework. Pruebas contra el límite físico de 100 caracteres, idempotencia y tipos de notificación.
- DholePricingService 1.16.1 → 1.16.2; Web 1.43.2 → 1.43.3; System/ecosistema 1.43.3 → 1.43.4. CI/staging/SMTP pendientes. Despliegue de producción solo con autorización expresa.

## [1.16.1] - 2026-11-12

- PATCH DH-20261112-DYNAMICS-IDTRA-FIRST10-117: el mapeo de QUO hacia Dynamics acepta listas de más de 10 IDTRA, normaliza y deduplica manteniendo el orden y solo envía las primeras 10 referencias a new_idtra1..10 y a la descripción de Dynamics.
- Conserva todos los IDTRA en el snapshot, el historial y la QUO de Pricing; no cambia montos, RateId, revisión, idempotencia ni el control de lookups faltantes. Incluye regresión con los 23 IDTRA de QUO-00000-000552.
- DholePricingService 1.16.0 → 1.16.1; ecosistema Dhole 1.43.2 → 1.43.3 (master previo 1.43.1). CI y staging pendientes; producción sin autorización. REST, Outbox y SignalR existentes sin cambios.

## [1.16.0] - 2026-11-12

- MINOR DH-20261112-PRICING-RESEND-CHOICE-114: el reenvío manual de QUO aceptadas permite escoger notificación de Apertura con PDF y respaldos, correo de cotización enviada según CRM o aviso preliminar de aceptación SIN PDF.
- Corrige el fallo genérico de reenvío (QUO-00000-000609) diferenciando etapas Reports/PDF, adjuntos y Outbox con códigos de error explícitos. La alternativa sin PDF es voluntaria, está identificada como incompleta y no autoriza abrir trámite sin los documentos necesarios.
- Endpoints existentes conservados; /acceptance-email/resend acepta notificationType en allowlist e idempotencia por requestId. Los destinatarios de cotización se validan mediante el resolver CRM existente; no permite emails arbitrarios.
- DholePricingService 1.15.0 → 1.16.0; DholeWeb 1.42.0 → 1.43.0; ecosistema Dhole 1.43.0. Compatible con REST/SignalR/Outbox; no modifica el framework, historial comercial ni IDTRA.
- CI, staging y entrega SMTP deben verificarse antes de declarar completado el incidente.

## [1.15.0] - 2026-11-12

- MINOR DH-20261112-PRICING-ACCEPTANCE-MAIL-113: aceptación desde Pricing incluye a pricingcf@castrofallas.com y al vendedor en CC para que Apertura y el equipo comercial reciban visibilidad consistente.
- Cuando falla el PDF o la preparación del Outbox, el API conserva la aceptación y responde 202 con aviso; se agrega reintento controlado e idempotente para QUO ya aceptadas, incluida QUO-00000-000609.
- Incluye POST /api/pricing/rates/{rateId}/acceptance-email/resend para reenvíos manuales intencionales, idempotentes por operación, confirmados mediante DhModal en Web.
- Componente DholePricingService 1.14.0 → 1.15.0 y ecosistema Dhole 1.42.0. Sin cambio de esquema ni framework; REST, SignalR y Outbox vigentes. CI/staging pendientes; sin despliegue de producción.

## [1.14.0] - 2026-11-11

- MINOR DH-20261111-PRICING-QUO-LINKED-104: nuevo estado comercial QUOVinculada para cotizaciones cuya operación fue aceptada bajo otra QUO del mismo cliente. El vínculo a la QUO aceptada es obligatorio, persistente y validado en Pricing.
- El módulo Web muestra «Cliente aceptó otra QUO» con búsqueda, selección y navegación al documento aceptado; las tarifas vinculadas se muestran por separado y no computan como vencidas o no aceptadas.
- Componente DholePricingService 1.13.0 → 1.14.0, ecosistema Dhole 1.37.0. Contratos REST, SignalR e infraestructura Outbox preservados. CI/staging pendientes; sin autorización de producción.

## [1.13.0] - 2026-11-11

- MINOR DH-20261111-CRM-QUOTE-MULTI-CONTACTS-102: varios contactos de cuenta seleccionados para todas las cotizaciones futuras, con copia al vendedor asignado. Validación CRM previa al Outbox de cada correo; envío individual por contacto sin revelar otros destinatarios.
- Compatible con REST y arquitectura realtime existente. Ecosistema global 1.35.0. CI y staging pendientes.

## [1.12.0] - 2026-11-11

- MINOR DH-20261111-CRM-ACCOUNT-QUOTE-DELIVERY-093: destinatarios permanentes por cuenta para todas las cotizaciones futuras, con validación en CRM antes del Outbox.
- Solo al vendedor, o al contacto elegido con copia al vendedor. REST, realtime y procesamiento idempotente existentes.
- Ecosistema 1.33.0; CI y staging pendientes.

## [1.11.3] - 2026-11-11

- PATCH DH-20261111-PRICING-SELLER-REQUEST-HISTORY-093: GET /api/pricing/rate-requests/by-rate/{rateId}/history de solo lectura, que devuelve la solicitud original y las modificaciones vinculadas a una QUO sin alterar payloads, estados ni revisiones existentes.
- Compatible con pricing.rate.view, coordinado con Web 1.32.2 y ecosistema 1.32.2. CI/staging pendientes. Producción no autorizada.

## [1.11.2] - 2026-11-11

- PATCH DH-20261111-PRICING-NONFCL-DUPLICATE-091: copias editables de LCL, FTL, LTL, aéreo y aéreo consolidado toleran marcadores internos de proveedor, catálogos de equipo terrestre y referencias históricas no-FCL; FCL mantiene validación estricta de navieras y contenedores marítimos.
- Copia ruta, carga, servicios, volumen cobrable, almacenamiento e impuestos; sin cambios de REST, SignalR, migraciones ni framework. CI y staging pendientes, sin autorización de producción.

## [1.11.1] - 2026-11-11

- PATCH DH-20261111-CRM-QUOTE-SELLER-ACCESS-090: permite que el vendedor autorizado de una cuenta CRM envíe una QUO creada por otro usuario de Pricing, sin quedar bloqueado por el middleware de propiedad de solicitudes.
- Excepción restringida a PATCH /api/pricing/rates/{id}/status y a scopes crm.quote.read + crm.account.update; Pricing verifica vínculo a cuenta, visibilidad CRM, contacto y vendedor antes de confirmar la transición y el Outbox. No amplía permisos generales de Pricing.
- Release correctivo de 1.11.0, coordinado con DholeSystem 1.31.1. CI/staging pendientes y producción no autorizada.

## [1.11.0] - 2026-11-11

- MINOR DH-20261111-CRM-QUOTE-DELIVERY-089: permite enviar las cotizaciones vinculadas a cuentas CRM al vendedor asignado o a un contacto activo seleccionado, con copia exclusiva al vendedor asignado.
- Resuelve contactos y ejecutivo en CRM con permisos del solicitante antes de crear el Outbox; el PDF comercial se adjunta y no se exponen enlaces privados de Dhole al cliente. Conserva el flujo anterior y la infraestructura de notificaciones idempotente.
- Release coordinado con DholeWeb 1.31.0 y DholeSystem 1.31.0; CI/staging pendientes; producción no autorizada.

## [1.10.1] - 2026-11-11

- PATCH DH-20261111-PRICING-OPENING-ATTACHMENTS-084: backport de develop para que cada apertura adjunte PDF comercial, soportes de todas las solicitudes relacionadas y documentos finales de la cotización, deduplicados por ID de Storage.
- El contenido se captura en el Outbox, con controles de 30 archivos/14 MiB e indicación de documentos no disponibles; coordinado con Notifications 1.3.1 y System 1.25.2. CI y validación de staging obligatorios antes de promover master.

## [1.10.0] - 2026-11-10

- MINOR DH-20261110-CRM-LEAD-QUO-PARITY-082: Dashboard oficial de QUO por ClientLeadId y reconciliación manual de QUO históricas a prospectos, con confirmación superadministrada. No permite reasignar cotizaciones de cuentas/prospectos distintos, no modifica montos ni estados, sincroniza solicitudes por RateId.
- Conserva el release de tarifas vencidas 1.9.12; contratos REST existentes y realtime compatibles. CI y staging verificados para el batch previo de develop.

## [1.9.12] - 2026-11-10

- PATCH DH-20261110-SELLER-EXPIRED-081: permite que el vendedor asignado acepte o rechace cotizaciones vencidas mediante el endpoint de decisión ya existente. Conserva fecha de vigencia, auditoría, idempotencia y confirmaciones de apertura; requiere motivo para rechazo.
- Solicitar modificación ya era válido con Expired; no cambia la seguridad ni contratos REST/SignalR.

## [1.9.11] - 2026-11-10

- PATCH DH-20261110-CRM-HIDE-TARIFARIO-067: CRM > Cuentas > Cotizaciones > pendientes excluye antes de contar y paginar las QUO cuyo cliente histórico contenga «TARIFARIO», sin distinguir mayúsculas. La búsqueda, el total y la selección masiva reciben resultados filtrados desde Pricing.
- No se eliminan ni modifican tarifas, cotizaciones vinculadas, importes o estados. Permisos y contratos REST conservados.

## [1.9.10] - 2026-11-10

- PATCH DH-20261110-PRICING-CRM-REQUEST-IDENTITY-067: la fuente de modificación devuelve el identificador CRM, nombre del cliente y ejecutivo actuales de la cotización sin reintroducir datos antiguos de la solicitud original. Cotizaciones históricas editables; sin cambios de esquema ni framework. Release global Dhole 1.17.12, CI y staging pendientes.

## [1.9.9] - 2026-11-10

- PATCH DH-20261110-PRICING-REQUEST-CURRENT-CLIENT-066: las solicitudes asociadas muestran el cliente y ejecutivo vigentes de su tarifa en bandejas, dashboard y detalle, incluso si se crearon antes de la migración CRM. Los cambios de cliente realizados desde el wizard se guardan junto con las solicitudes vinculadas en el mismo SaveChanges. Se preserva el historial original de modificaciones, estados, SLA, revisiones e importes.

## [1.9.8] - 2026-11-10

- PATCH DH-20261110-CRM-QUO-MODIFICATION-REQUEST-SYNC-065: al vincular o resincronizar una QUO con una cuenta CRM, actualizar en la misma transacción el cliente y ejecutivo de todas sus solicitudes asociadas, incluidas las modificaciones abiertas e históricas; respetar diferencias solicitadas, payload original, estados, revisiones y SLA. Sin modificaciones al framework ni al esquema de datos.

## [1.9.7] - 2026-11-10

- FIX DH-20261110-PRICING-SELLER-MULTI-POE-064: completar la importación explícita de MSTest en las pruebas de regresión de POE múltiples FCL, manteniendo el contrato de la versión 1.9.6 sin cambios de esquema ni de comportamiento de API.

## [1.9.6] - 2026-11-10

- PATCH DH-20261110-PRICING-SELLER-MULTI-POE-063: el API de Pricing devuelve selectedPoeIds y selectedPoeNames en solicitudes de Ventas, en la bandeja de Pricing y en las vistas del vendedor. Valida que POE múltiples sean únicamente FCL, pertenezcan a la selección y no estén repetidos. La lista completa se incluye en las notificaciones de nuevas solicitudes y en la ruta mostrada a Pricing; los campos principales PoeId/PoeName y los formatos históricos siguen siendo compatibles. No se requiere migración de base de datos.

## [1.9.5] - 2026-11-10

- PATCH DH-20261110-PRICING-CRM-EXECUTIVE-059: compatibilidad validada del guard de identidad comercial existente: los payloads desde DholeWeb 1.17.3 incluyen executiveUserId del ejecutivo asignado en CRM. El middleware ya exige un vendedor Auth activo y conserva el caso especial Castro Fallas; no se debilitan permisos ni cambian contratos REST.
- Corrección funcional exclusiva de DholeWeb; versión de Pricing coordinada para el release global 1.17.3. Sin cambios en precios, persistencia o esquema.

## [1.9.4] - 2026-11-10

- PATCH DH-20261110-CRM-QUO-SUPERADMIN-058: rol de superadministración obligatorio en el catálogo de QUO históricas, búsqueda de candidatas, conciliación de vínculos y sincronización de cliente; se preservan los scopes anteriores.
- Acceso de usuarios ordinarios a cotizaciones por cuenta, KPI e historial continúa sin cambios. Pruebas de autorización por roles y rechazo a administradores estándar. Coordinado con DholeWeb 1.17.2.

## [1.9.3] - 2026-11-10

- PATCH DH-20261110-CRM-QUO-LIVE-057: GET /api/pricing/rates/crm-account/{accountId}/dashboard agrupa el estado oficial de todas las QUO vinculadas a esa cuenta, sin depender de oportunidades CRM ni límites de paginación.
- La reconciliación manual confirmada acepta hasta 1000 QUO por operación atómica; mantiene la protección contra cotizaciones de otra cuenta y preserva datos comerciales. Los listados por cuenta excluyen tarifarios que no son QUO.
- Coordinado con DholeWeb 1.17.1 / DholeSystem 1.17.1.

## [1.9.2] - 2026-11-09

- PATCH DH-20261109-CRM-QUO-LINK-SYNC-056: asociación histórica QUO ahora actualiza RateHeader.ClientName, ExecutiveName y RateName desde CRM, conserva importes, revisiones y estados y emite evento de dominio.
- Endpoint para sincronizar tarifas previamente vinculadas, idempotente y con protección contra reasignación. Release coordinado Web 1.16.1, ecosistema 1.16.2; previa validación de staging.

## [1.9.0] - 2026-11-09

- MINOR: Catálogo completo server-side de QUO históricas vía GET /api/pricing/rates/crm-legacy-catalog y reconciliación manual confirmada con cuenta CRM.
- Solo se pueden asociar QUO sin cuenta/prospecto; preserva el histórico comercial, datos financieros y las APIs REST existentes. Registro de auditoría.
- Release DH-20261109-CRM-LEGACY-QUO-CATALOG-055 con DholeWeb 1.16.0 y ecosistema 1.16.0.

## [1.6.0] - 2026-11-09

- Asociación y migración manual de cotizaciones antiguas a cuentas CRM con UUID sin alterar valores.

# Changelog

## [1.5.22] - 2026-11-09

- PATCH QUO-00000-000269: el endpoint comercial expone currentRateStatus desde la cabecera vigente, además del status histórico de la revisión publicada. Las solicitudes realmente abiertas siguen marcándose de forma independiente mediante pricingModificationActive.
- Conservar la última revisión comercial publicada y ocultar importes/costos/borradores no enviados; la nueva propiedad solo contiene el estado del workflow. Release DH-20261109-QUO269-SELLER-STATUS-053 con DholeWeb 1.12.22, ecosistema 1.12.22 (master).

## [1.5.21] - 2026-11-09

- PATCH: endpoint de tarifas del vendedor distingue la revisión comercial sin publicar (`revisionPending`) de una solicitud de modificación que permanece abierta (`pricingModificationActive`).
- No cambia los estados de envío, el PDF ni la autorización; preserva la última cotización enviada y oculta la revisión nueva hasta su publicación.
- Release DH-20261109-SELLER-PRICING-STATUS-052 (master candidate); DholeWeb 1.12.21 / ecosistema 1.12.21.

## [1.5.20] - 2026-11-09

- MultiQUO establece UseAllInPresentation por alternativa FCL Panamá → Costa Rica en el servidor; no hereda el estado ALL IN de otro POE.
- Mantiene líneas financieras internas para detalle y PDF, sin alterar cálculos ni los contratos REST.
- Release coordinado DH-20261109-PRICING-FCL-PANAMA-ALLIN-049 con DholeWeb 1.12.18. Requiere CI y staging antes de master.

## [1.5.19] - 2026-11-09

- Endpoint opt-in `groupQuotes=true` para Gestión de tarifas: la MultiQUO entrega una única fila representativa (la seleccionada, o el ancla inicial), con conteo, paginación y número principal correctos.
- Conserva cada subcotización y su ID original, el acceso a los detalles y la compatibilidad de los demás consumidores REST.
- Release coordinado DH-20261109-PRICING-QUO-PORT-ISOLATION-048 con DholeWeb 1.12.17, que aísla el POE y los campos marítimos manuales por alternativa.
- Requiere compilación, pruebas y validación de staging antes de promover a master.

## [1.5.18] - 2026-11-08

- Release coordinado `DH-20261108-PRICING-RATE-SELECTION-047` con DholeWeb 1.12.16: el asistente FCL vuelve a conservar el RateId elegido por POE/naviera y se bloquea por CI cualquier binding de estado eliminado durante las transformaciones Vite.
- Servicio de Pricing: solo versionamiento y metadatos de compatibilidad; los endpoints REST, el estado de importaciones, las tarifas, los precios y la persistencia permanecen intactos.
- Validar CI, smoke del wizard minificado y staging antes de producción.

## [1.5.17] - 2026-11-08

- Release coordinado `DH-20261108-PRICING-SETUP-TDZ-046` con DholeWeb 1.12.15: estabiliza «Crear tarifa» evitando la referencia anticipada a `form` en un watcher insertado por Vite.
- Solo metadatos; conserva contratos REST, lógica, tarifas y datos. CI y staging obligatorios.

## [1.5.16] - 2026-11-08

- Release coordinado `DH-20261108-PRICING-SETUP-TDZ-045` con DholeWeb 1.12.14 para corregir el error de inicialización Vue en «Crear tarifa».
- Sin cambios en endpoints de Pricing, persistencia, tarifas ni reglas de cálculo; mantiene compatibilidad con el frontend corregido.
- Requiere pruebas de montaje real en navegador y validación CI/staging antes de promover a master.

## [1.5.15] - 2026-11-08

- Release coordinado `DH-20261108-PRICING-RENDER-GUARD-044` con DholeWeb 1.12.13 para recuperar el renderizado del asistente FCL y eliminar referencias de cobertura tempranas en el frontend.
- Mantiene compatibilidad íntegra con los endpoints, importaciones, tarifas y RateId existentes. No modifica algoritmos, persistencia, ni datos de producción.
- Aplicar tras validación CI y staging y registrar versionado global del release.

## [1.5.14] - 2026-11-08

- Release coordinado `DH-20261108-PRICING-BLANK-043` con DholeWeb 1.12.12 para restaurar la pantalla «Crear tarifa» después del error de inicialización JavaScript de 1.12.11.
- Compatibilidad de las mismas consultas, importaciones y selecciones FCL con el frontend corregido, sin modificar datos, entidades, contratos REST ni algoritmos del servicio.
- Validación y despliegue de staging antes de integración definitiva a master.

## [1.5.13] - 2026-11-08

- Release coordinado `DH-20261108-FCL-OFFER-COVERAGE-042` con DholeWeb 1.12.11, corrigiendo la distinción entre ofertas FCL únicas y registros fuente.
- Los IDs de tarifa, precios y vigencias importadas continúan íntegros. Sin cambios de contratos REST ni esquema de datos.
- CI y despliegue staging requeridos antes de integración final a master.

## [1.5.12] - 2026-11-08

- Release coordinado con DholeWeb 1.12.10 para recuperar el renderizado estable de Pantalla 5 FCL (hotfix `DH-20261108-FCL-RESTORE-RENDER-041`).
- Sin cambios en contratos REST, persistencia ni valores de tarifas importadas. Mantiene compatibilidad API.
- Integración mediante ramas intermedias y validación CI/staging obligatoria antes de producción.

## [1.5.11] - 2026-11-08

- Release coordinado `DH-20261108-FCL-BLANK-SCREEN-040` para resolver la pantalla negra al cargar 110 tarifas FCL en DholeWeb 1.12.9.
- Contrato de Pricing sin cambios; los registros de importación, correos y tarifas no se modifican.
- CI y staging obligatorios antes de cualquier integración a master y producción.

## [1.5.10] - 2026-11-08

- Release coordinado `DH-20261108-FCL-CARRIER-CARDS-SELECTION-039` con DholeWeb 1.12.8 para la agrupación real de tarifas FCL por naviera y POE y selección por RateId.
- No altera el contrato REST ni las tarifas persistidas, reaprovisiona la versión de Pricing y conserva todos los registros de origen.
- CI y staging requeridos antes de integración a master y producción.

## [1.5.9] - 2026-11-08

- Release coordinado con DholeWeb 1.12.7 para agrupación visual de tarifas FCL equivalentes.
- Conserva contratos REST, tarifas persistidas y los ID originales de origen, sin migraciones ni eliminación de datos.
- Release `DH-20261108-FCL-VISUAL-GROUPS-038`, CI/staging obligatorios antes de producción.

## [1.5.8] - 2026-11-08

- Release coordinado con DholeWeb v1.12.5 para consolidación FCL por identidades canónicas en la pantalla 5.
- Conserva contratos REST, registros importados e identificadores de tarifas existentes; no requiere migraciones de datos.
- Release `DH-20261108-FCL-VISIBLE-DEDUP-036`. CI y staging obligatorios antes de master y producción no autorizada.

## [1.5.7] - 2026-11-08

- PATCH coordinado con DholeWeb 1.12.4 para corregir la presentación FCL de ofertas comercialmente repetidas y la expansión de sub-QUO guardadas en modo view.
- No cambia el contrato REST ni la persistencia de Pricing; conserva el manejo idempotente de la sub-QUO final y PDF individual de releases anteriores.
- Release `DH-20261108-PRICING-VIEW-ACCORDION-FCL-UNIQUE-035`, sujeto a CI y staging.

## [1.5.6] - 2026-11-08

- Release coordinado con DholeWeb v1.12.2 para presentar una sola tarjeta por oferta FCL equivalente con vigencias superpuestas y sin eliminar registros de Pricing.
- Promueve a master la finalización irrevocable de multiQUO de 1.5.5: la alternativa seleccionada se renombra a la QUO comercial sin sufijo, se bloquean las demás y el PDF pasa a individual.
- Conserva compatibilidad de APIs REST y validaciones de versión, estado e integridad de migraciones.
- Release `DH-20261108-FCL-EQUIVALENT-RATES-033` sujeto a CI y staging.

## [1.5.5] - 2026-11-08

- Finalización irrevocable de multiQUO FCL: la subcotización seleccionada adquiere la QUO base, conserva su RateId y deja de permitir seleccionar o modificar alternativas descartadas.
- PDF individual del registro definitivo desde cualquier enlace del grupo; el PDF múltiple solo aplica antes de la elección.
- Migración de grupos previamente seleccionados sin alterar el parent_rate_id ni los historiales; controles de estado comercial para las alternativas descartadas.
- Release DH-20261108-MULTIQUO-FINAL-INDIVIDUAL-032, compatible con DholeWeb v1.11.6, sujeto a CI y staging.

## [1.5.4] - 2026-11-07

- Publica selectedRateId en los grupos de QUO y prioriza la sub-QUO seleccionada en los PDF sin modificar la identidad del grupo.
- Release `DH-20261107-MULTIQUO-PRINCIPAL-DEDUP-ACCORDION-030` coordinado con DholeWeb v1.11.5; requiere CI y staging, sin autorización de producción.

## [1.5.3] - 2026-11-07

- Versionado coordinado de compatibilidad del contrato MultiQUO para el traspaso del Inland seleccionado por cada POE y naviera, sin cambios incompatibles de API.
- Release `DH-20261107-FCL-HAULAGE-HANDOFF-028`. Integración primero en `develop`, validación staging y promoción del mismo lote a `master`.

## [1.5.2] - 2026-11-07

- El índice PDF multiQUO utiliza el Value comercial de la moneda, no el identificador CUR interno; añade pruebas de regresión.
- Release DH-20261107-MULTIQUO-VALUE-INDEX-027. Merge coordinado a develop y master sujeto a CI y staging.

## [1.5.1] - 2026-11-07 (pendiente de CI/staging)

- Genera PDF desde cualquier subQUO con índice de todas las alternativas guardadas y datos independientes por ruta, naviera y Ocean Freight; conserva el flujo individual histórico.
- Release DH-20261107-MULTIQUO-PERSISTED-PDF-026; sin autorización de despliegue a producción.

## [1.5.0] - 2026-11-07 (en validación)

- API FCL multiQUO: creación atómica por POE/naviera, consulta de grupo, selección comercial exclusiva y guardas ante aceptación errónea.
- Reutiliza la transacción de consecutivos/Outbox y conserva costos, rutas y tarifas por subQUO.
- Release DH-20261107-PRICING-MULTIQUO-025: staging pendiente, sin autorización de producción.


## [1.4.0] - 2026-11-06 (en desarrollo)

- Introduce las reglas de dominio para numeración estable de sub-QUO A..Z/AA, deduplicación por POE/naviera/haulage y prevalidación de selección exclusiva.
- Agrega pruebas unitarias del modelo. Pendientes: persistencia EF, API transaccional, integración con Dynamics, eventos realtime y documento consolidado.
- Release coordinado DH-20261106-MULTI-QUO-018; todavía no desplegado.


## [1.3.0] - 2026-11-06

- Permite guardar la ruta y los comentarios de la naviera como campos independientes y opcionales por cotización.
- Expone ambos campos en creación, edición, consulta y generación del PDF; agrega migración de columnas sin afectar cotizaciones previas.
- Release DH-20261106-CARRIER-ROUTE-COMMENTS-017, ecosistema Dhole 1.4.0.

## [1.2.8] - 2026-11-06

- Persists independent pickup and delivery addresses for inland transportation services in the rate API, database and response.
- Keeps geographic coordinates optional and preserves existing location information for legacy API callers.
- Adds a compatible JSONB migration for the new structured service locations.

## [1.2.7] - 2026-11-06

- Resolves Dynamics new_equipo aliases for 26/48/53-foot FTL equipment when Pricing writes pies, feet or ft and the Dataverse catalog uses quote marks.
- Fixes QUO-00000-000546 equipment mapping without changing RateId, IDTRA, currency, commercial totals, quote revision or idempotency.
- Rejects mismatched trailer lengths, tonnage and FCL/FTL choices; adds integration regression tests.

## [1.2.6] - 2026-11-06

- Impide el cierre automático de solicitudes de modificación por avances de revisión o por el estado comercial de la QUO.
- Exige confirmación explícita para cancelar modificaciones y recupera únicamente cancelaciones huérfanas sin auditoría.
- Conserva solicitudes abiertas durante preparación, SLA y trabajo del proveedor; agrega pruebas de regresión.


## [1.2.5] - 2026-11-05

- Sustituye confirmación manual por despliegue automático al integrar master.
- Mantiene verificaciones de Dynamics, EF, imágenes y healthchecks antes y después del deploy.
- Incrementa SemVer de Pricing y metadatos del ecosistema.

## [1.2.4] - 2026-11-05

- Allows creating client QUOs from management-approved master tariffs before their validity start date, preserving both master validity dates and the exact commercial snapshot.
- Continues to reject expired tariffs, unapproved masters and non-master or spot rates.
- Adds automated regression coverage for future-effective, currently valid, expired and unauthorized tariff application, with Pricing API build verification.

## [1.2.3] - 2026-11-05

- Removes the automatic `push` trigger from Pricing's production deploy workflow; production jobs no longer appear as skipped after each merge.
- Requires an explicit, checked confirmation and the `master` branch for every manual production deployment.
- Blocks production container replacement unless the built Pricing image contains the active FTL 5-ton category mapping and Docker Compose does not override it incorrectly.
- Preserves existing Dynamics credential checks, EF migration validation, health probes and quote report smoke tests.
- Aligns production workflow across `develop` and `master`, adds dedicated policy CI and prevents cancellation of an active release.


## [1.2.2] - 2026-11-05

- Enables an explicit, existing Dataverse 24-foot / 7-ton capacity category for Pricing 24-foot / 5-ton FTL requests, without inventing a Dynamics option.
- Preserves the original 5-ton equipment text in `new_cantidadequipos` and never modifies rates, totals, IDTRA or RateId.
- Adds environment-specific mapping configuration and integration regression tests for Development, Staging and Production.
- Keeps all other unrecognized or ambiguous equipment choices blocked instead of guessing.


## [1.2.1] - 2026-11-05

- Fixes Dynamics `new_equipo` resolution across the 22 catalog labels (FCL, FTL, LCL, LTL).
- Normalizes suffixes and aliases, while preserving full container combinations and tonnage.
- Supports validated, explicitly approved equipment alias configuration for catalog mismatches.
- Prevents 5-ton/24-foot vehicles from silently being reported as 7-ton/24-foot equipment.
- Adds integration regression tests for catalog options, ambiguous matches and overrides.


## [1.2.0] - 2026-11-05

- Incorporates universal Dhole SemVer policy with GitHub Actions checks.
- Synchronizes service assembly metadata with the ecosystem version.
- Adds permanent Codex instructions and coordinated release requirements.
