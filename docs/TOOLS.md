# The AI app's own tools

The AI app's own actions are tools of the base's tool door (`POST /api/mcp/v1`, TOOL-01): a person's access token, or the hub's statement, calls them as exactly that person. The owner's decision of 22 Dec: "a person decides" is no reason for `[NoTool]` any more, because every write waits for the person's yes at JulOS; deleting and taking away what only the person can give back are dangerous (always asks); **never a tool: keys, passwords, sign-ins, giving or widening rights, the approvals themselves.** The AI may take rights away, never give them.

Every tool has an English line in `src/Ai/Texts/tools.en.txt` (one line per argument too), and every tool that changes data has `aitool.<name>.title` and `.text` in `de.txt` and `en.txt` for the page "AI tools". The undo of a tool is the tool named in `Undo`; a dangerous tool has none (the base allows an undo only for a routine tool), its way back is the bin (30 days) and a restore tool. The main tools (`Main`) are the six the chat lists at once; every other tool is found by `find_tools` and listed with `{"all": true}` (docs/CHAT.md, docs/MCP.md).

| Tool | Kind | Danger | Undo |
|---|---|---|---|
| `read_ai_overview` (main), `read_usage` (main), `read_models` (main) | read | | |
| `read_chats` (main), `read_chat` | read, only the person's own chats | | |
| `create_chat` | write | routine | `delete_chat` |
| `rename_chat` | write | routine | |
| `delete_chat` | write (to the bin) | dangerous | `restore_chat` brings it back for 30 days |
| `restore_chat` | write | routine | |
| `read_memory` (main) | read | | |
| `add_memory` | write | routine | `delete_memory` |
| `edit_memory` | write | routine | `revert_memory` |
| `revert_memory`, `restore_memory`, `restore_all_memory`, `set_memory_use` | write | routine | |
| `delete_memory` | write (to the bin) | dangerous | `restore_memory` |
| `clear_memory` | write (to the bin) | dangerous | `restore_all_memory` with the number it answers |
| `read_daily_note_today` (main), `read_daily_note_settings` | read | | |
| `save_daily_note` | write | routine | |
| `read_mcp`, `read_mcp_client` | read, the key only as its last four characters | | |
| `block_mcp_client`, `delete_mcp_client`, `disable_mcp` | write, takes rights away | dangerous | only the person lets an agent in or switches it on again |
| `cancel_mcp_approval` | write, ends a request that waits (through the door only one of the person's own agents, also for an administrator) | routine | |
| `read_apps`, `read_app`, `read_ai_totals` | read (`read_apps` and `read_app` show the key only as its last four characters) | | |
| `read_codex_reserve`, `read_chat_models` | execute (they ask the Codex container or the providers), so for now they ask for the person's approval like a write | routine | |
| `set_app_active` | write, only `active = false` (blocks) | dangerous | only the person unblocks |
| `update_app` | write, only what gives the app no more than before | dangerous | only the person gives it back |
| `set_provider_enabled` | write, only `enabled = false` | dangerous | only the person switches on |
| `set_free_only` | write, OpenRouter offers only free models (`enabled = true`) | dangerous | only the person allows paid models again |
| `save_ai_settings` | write, AI off, default model, a lower reserve | dangerous | only the person switches on or raises |
| `save_person_limits` | write, only lower limits | dangerous | only the person raises |
| `set_app_speech`, `set_app_images` | write, only lower limits of an app (null takes the right away) | dangerous | only the person raises or allows |
| `set_app_models` | write, the model of each task of an app, only among what the app may use | dangerous | the person chooses again |
| `set_app_order` | write, what an app uses first (at most five models it may use, as written or most room first); a new model that costs money is refused (`order_needs_proof`) | dangerous | the person sets it again |
| `set_provider_amount` | write, the dollars a month a provider may cost, only shown | routine | |
| `set_paid_speech` | write, only `false` | dangerous | only the person switches on |
| `test_provider`, `codex_self_test_now` | execute (use a little quota) | routine | |

**The marks of base** (decisions 904, 905; docs/CHAT.md, "Text of strangers"): `ForeignText` on every read whose answer can hold app text, a model's text made from it or text of other people (`read_chats`, `read_chat`, `read_daily_note_today`, `read_memory`, `read_mcp`, `read_mcp_client`, `read_apps`, `read_app`, `read_usage`, `read_models` and `read_chat_models` (names written by the providers), and `delete_memory`, which answers with the line). `GoesOut` on `save_daily_note` (it chooses which outside provider gets the person's day from then on) on `save_ai_settings` (it picks the default provider, the same reason) on `set_app_models` (it picks the model, and so the provider, for a task of an app) and on `set_app_order` (the same for all its calls); `GoesOut = false`, after looking, on `set_provider_amount`, `test_provider`, `codex_self_test_now`, `read_codex_reserve` and `read_chat_models`. A test holds that no tool leaves it unsaid (`ToolMarks.UnsaidOut`).

**Never a tool (`[NoTool]` with its reason):** `create_app`, `widen_app`, `unblock_app`, `rotate_app_key`, `delete_app` (rights and keys), `create_mcp_client`, `unblock_mcp_client`, `rekey_mcp_client`, `enable_mcp`, `set_mcp_client_person` (rights; only the person gives rights), `enable_provider`, `enable_provider_trust`, `set_provider_trusted`, `set_provider_key`, `clear_provider_key`, `connect_provider`, `allow_paid_models`, `set_model_favorite` (the person's own star), `widen_ai_settings`, `widen_person_limits`, `set_app_media` and `widen_app_media` (the app page's one button for both kinds; the tools are `set_app_images` and `set_app_speech`), `widen_paid_speech`, `widen_app_order`, the Codex sign-in and sign-out, `run_suggestion`, `decline_suggestion` (the person's own press of a card), `save_memory_proposal`, `decline_memory_proposal`, `undo_memory_proposal`, `continue_daily_note_in_chat`, the pages' own reads (`export_memory`, `read_chat_title`, `read_chat_after`, ...), the chat turns, `read_room` (a helper of the pages), and every service of the doors for other apps (`gateway_*` including speech and pictures, `system_*`: the area Door never is a tool).

Tests: `tests/Ai.Tests/OwnToolsTests.cs` (another person never reads, changes or deletes a chat or a line of the memory through the door; the agent reads never show a key; the AI cannot widen; a dangerous tool lists `destructiveHint`; no rights service is listed; every service carries one mark).
