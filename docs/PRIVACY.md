# Privacy and data handling

This application does not create a Yui cloud account or send analytics to a Yui-operated collection service.

## What stays on your device

Conversation text, saved answers, imported avatars, thumbnails and character settings stay in the app's local data directory until you delete them. Text history is separate from the limited context sent to the AI. Generated audio is temporary and is not a permanent audio archive. Secret Mode skips conversation-history saving; manually saving an answer is still an explicit user action.

Character memories are stored on your device separately for each character. The app can save selected user statements about preferences or information to remember; you can also add, edit, pin and delete memories. Characters do not share these records with one another. Relevant memories may be included in a request to your selected AI, including when you change between on-device AI and an online provider. Secret Mode can read existing ordinary memories but does not write new conversation history or character memories. Deleting character memories does not delete separate conversation-history archives, personality settings or records on a Backend server. These stores have their own management controls. Memory retrieval and AI interpretation are not guaranteed to be complete or accurate.

On-device AI generates replies locally. Lookups and optional search can still use the network as described below. Model downloads contact their hosting service, which can see ordinary download metadata such as your IP address. Optional Kokoro English voice data comes from GitHub and optional Irodori Japanese voice models come from Hugging Face. These downloads do not include your conversation text or reference recordings. The app's three Irodori reference voices are synthetic, and speech synthesis runs locally after installation. Platform speech services follow the OS permission and processing rules. Some OS recognizers may use the network.

On iOS/macOS, the app saves your direct OpenAI key in the system Keychain. Existing app-settings keys are migrated after successful secure storage. Windows/Android save the key in application settings rather than the Apple Keychain. Clear the API key in Settings and save to remove it. Keychain items can survive uninstalling the app.

## What is sent when using connected services

The app asks before sending content to OpenAI or a Backend for the first time. A different Backend URL requires new permission. Help → Quick guide → Privacy lets you withdraw permission for future requests. Declining leaves that content unsent.

| Route | Recipient and data |
| --- | --- |
| Direct OpenAI | OpenAI receives your API key, messages, recent context, relevant character memories, character and response instructions and any audio/images sent for transcription or analysis. Web search may use external search providers. See [OpenAI's privacy policy](https://openai.com/policies/privacy-policy/). |
| Backend | Your selected server receives messages, context, relevant character memories, character and response instructions, audio, images, voice requests and app-generated user/character identifiers as needed. Its configuration determines onward AI/TTS providers, database storage, logging and retention. The app's direct OpenAI key is not forwarded to this Backend. Use a server whose operator and policies you trust. |
| Native/local TTS | Speech synthesis processes the text on your device. A separate TTS server follows that server's own settings and retention. |

**Documents, analysis and image tools.** With OpenAI Direct, you confirm each document submission, analysis or image generation/editing request. OpenAI receives your instructions and attachments. On Mac and Windows, the document picker captures a copy when you select a file. OpenAI receives its name and contents when you send it. PDF and Office files are sent in full, including hidden sheets and comments. If you explicitly request web search with a document, search terms may include details from it. Analysis uses a temporary OpenAI computing environment. Save any results you want to keep. Replies may quote private content in your history.

Secret Mode does **not** disable network requests or override the receiving provider's retention. Withdrawing permission does not erase already transmitted data. For server-side retention or deletion, contact the server administrator or service provider. The self-hosted Backend offers character-memory/history management; it is not a centrally operated Yui account service.

## Time, weather, rail routes and web search

These lookups can use the network even with on-device AI. Each service can see connection details such as your IP address. The dedicated time, forecast and rail requests omit the chat transcript. The question and reply may still appear in local history and later conversation context.

| Request | What leaves the device |
| --- | --- |
| Current date or time | The app asks `utctime.app` for the time without sending your message or requesting separate permission. It can also check the time for a restaurant search about places open now. |
| Weather in Japan | The Japan Meteorological Agency receives a forecast area code. It does not receive your coordinates from the app. |
| Weather where you are | On iPhone and Mac, asking for local weather can trigger a one-time location reading with OS permission. Apple's location service uses the coordinates to look up a Japanese prefecture and municipality. The app uses that place name to select the forecast area. It does not add GPS coordinates to the chat. You can decline location access and type a place instead. |
| Rail routes in Japan | Transit (`api.transit.ls8h.com`) receives station names and IDs, travel date and time, and whether the time is for departure or arrival. |

The app remembers your first approval separately for the weather and rail services. To be asked again, open Attachments & tools → Search providers → Reset search confirmations. Manage location access separately in your device's privacy settings.

**Optional search for on-device or Backend chat** is off by default. If enabled, the search terms go to your chosen SearXNG server, Brave Search or OpenAI. The terms can include your entire question. With daily searches enabled, product questions can go to an approved provider without another prompt. Your selected AI uses the results to answer. In Backend mode the PC also receives the question and search results. To stop these additional searches, choose Off in Attachments & tools → Search settings. Your selected AI service may still have its own web search.

## Permissions and control

Microphone and camera access are used when you request voice input or camera input. Selected images and avatar documents are accessed through the platform picker; importing an avatar copies it into app-owned storage. Removing that imported copy does not remove the original file. Local history and saved answers can be deleted from History. Character and appearance data can be managed from Settings → Character.

On macOS, a locked Keychain or a changed development signature can prevent automatic key access. The app remains usable; Settings offers an explicit unlock action. An unread key is not erased by saving an empty field. OS authentication must be completed by the device owner.

## Optional character sync

When you first set up character sync, you confirm the scope before sending data. Your paired Backend receives the character name, personality instructions, memories and conversation records to calculate differences **before** you review and apply the changes. Once paired, the app can check for differences when it reconnects. Sync excludes API keys, avatars and voice settings. Other registered devices sharing that character can receive these records. See [device compatibility](RUNTIME_SUPPORT.md) for supported versions. Secret Mode disables sync.

The Backend Console can save conversations with a shared character, copy selected older Backend records into that character, and let you confirm relationships between original memories. These records can reach other registered devices on the next sync. Deleting or editing a source memory invalidates a relationship based on its old contents. The original Backend records remain after copying and must be deleted separately. CSV work in the Console processes the selected file on that PC without sending it to an external AI; the job and generated results remain on the Backend.

Revoking a device prevents future access; it does not erase copies already saved on that device. In updated apps, deleting local conversation history also removes automatic memories linked to those statements and clears the app's automatic sync backups. Older memories without a recorded conversation source remain separately managed. This local action does not erase independently saved exports, Backend records or copies on other devices. Review those locations separately when removing sensitive information.
