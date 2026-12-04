# T-1229 navigator admission: focused development evidence

- API base: `43c280300540857a62dafecafc00d38ef6eceb8b`. Platform dependency pin unchanged: `c9787df2b2b1daf38d7971c85b9b073962919293`.
- Shared strict navigation parser reads optional navigator definitions and seed-workspace bindings. Install checks fields and hierarchy edges against Records body identities in the declaring pack. The active projection and installer entry point are unchanged. Map, class edges, cross-pack targets, projection DTOs and rendering are not enabled.
- A .NET 11.0.100 focused build compiled the API's foundation-packs sources against the dependency assemblies in the existing exact-Platform-pin M11 evaluator bundle. A local runner invoked 20 new signed-pack installer rows and 13 unchanged navigation parser/admission rows. All 33 passed.
- The positive test uses the real exporter and installer, with a top-level Site, child Building, and Inspection providing two references; it exercises all three scope names. Negative rows assert literal admission codes from T-1229 and verify that the active seed and installed inventory remain unchanged. The class-edge refusal uses the existing unchecked fixture signer so export cannot mask the install check.
- Four individually compiled development mutations were killed by the corresponding literal installer test rows:

| Change | Killing test row |
| --- | --- |
| Ignore the Records parent flag | `parent` / `pack.nav.navigator_edge_not_parent` |
| Ignore the parent edge's target membership | `edge-target` / `pack.nav.navigator_edge_target_outside` |
| Ignore the default-presentation membership check | `default` / `pack.nav.navigator_default_not_offered` |
| Ignore the binding's navigator lookup | `navigator` / `pack.nav.binding_navigator_unresolved` |

- The two host source files in the navigation call-site inventory are byte-identical to those in the existing evaluator. The portable-PDB call-site inventory matched all 10 expected signatures, lines, and paths after mapping only the cached host build's external source prefix. The planted extra-call-site case passed. A fresh ordinary host build is still required.
- **Not qualification:** this is focused development evidence, not the required Stryker scoped report, full host tests, native API gate or PR checks. Normal restore did not progress past determining projects in this session. No baselines, gate settings, platform pin, or dependency files were changed.
