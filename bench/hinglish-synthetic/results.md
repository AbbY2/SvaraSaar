# Speech-to-text bench: hinglish-synthetic

17 clips, 87 s of audio, 8 Nov 2026, i7-1255U (12 logical CPUs), whisper.cpp CPU runtime, no GPU.

**These clips are synthetic**: the Windows English voices (David, Zira) read romanized Hinglish, because no
Hindi voice is installed. Their accent is the biggest source of error ("karenge" heard as "Karanj"), so
absolute WER is not meaningful here. Compare the settings with each other, and trust key-word recall most.
Record real clips with `svarasaar bench record bench\real --from bench\hinglish-synthetic\clips.json`.

| Model:language | Mean WER (lower is better) | Key-word recall | Wrong-script letters | Speed (one clip per call) |
| --- | --- | --- | --- | --- |
| small-q8_0:hi | 66 % | 66 % | 0.0 % | 0.3x |
| small-q8_0:en | 58 % | 77 % | 0.0 % | 0.7x |
| small-q8_0:auto | 58 % | 77 % | 0.0 % | 0.4x |
| large-v3-turbo-q5_0:hi | 56 % | 83 % | 0.0 % | 0.1x |
| large-v3-turbo-q5_0:en | 53 % | 84 % | 0.0 % | 0.1x |

Speed: each clip was transcribed alone, and Whisper pays for a full 30 s window every call. The live
pipeline packs clips into one window (5.3x real time for small on the English test meeting), so expect
roughly 6x the speeds above in real use. On this CPU, large-v3-turbo is about 6x slower than small.

## What this shows (provisional until real clips are scored)

- **large-v3-turbo finds more of the words that matter**: 83-84% key-word recall vs 66-77% for small.
- **en is never worse than hi here**, and auto-detect chose English for every clip (English-voice accent).
- **small in hi mode wrote a pure-English sentence in Devanagari** (clip 16, 109% WER). large-v3-turbo did not.
- **Hindi words come out romanized in every setting.** That is fine for AI notes, but PA found that en mode
  can translate real Hindi speech into English. Only real recordings can settle the default language.

## small-q8_0:hi

| Clip | WER | Key words | Heard |
| --- | --- | --- | --- |
| 01-lead-import-duplicate | 44 % | 2/3 | LeadImport main duplicate check nahi horuha, same email se do lead ban rahain |
| 02-p0-bug-qa | 91 % | 1/4 | yap0 bughy, kaltacqape deploy cardina |
| 03-fix-email-compare | 25 % | 4/4 | main LeadImportService main email compare fix car dunga |
| 04-prod-monday-uat | 67 % | 3/5 | PROD deploy Monday KO Karanj, Peli UAT PETest Karlo |
| 05-invoice-api-timeout | 85 % | 0/5 | अवोईस अपी अगर व्रस्पाज़े लुए रहा हाई, टाईमाच़ो रहा हाई. |
| 06-dashboard-filter | 67 % | 4/4 | dashboard PENIA filter chahi, date range or project k hisab s e |
| 07-stored-procedure-null | 64 % | 4/4 | stored procedure main null value, aRahiHi, iLy report, galad aRahiHi. |
| 08-client-update-today | 67 % | 3/3 | Priya, client KOAAJ Shmtak Update Bejdina |
| 09-merge-request-pushed | 45 % | 4/4 | merge request review Hougaia, main branch main push cardia |
| 10-login-captcha | 92 % | 2/4 | log in page PE-CAP-CHA-CAB-HAI-CAB-HAI-LOAD-NA-HI-HOTA, ISCO-CHECK-KAR-ALINA. |
| 11-sprint-stories-friday | 58 % | 4/4 | is sprint maintain stories backie hind, Friday tack close karney hind. |
| 12-server-disk-full | 62 % | 4/5 | server caudisk full Hogaia THA, logs delete car key space bonadia. |
| 13-angular-upgrade | 64 % | 3/4 | Angular Coversion Upgrade Karnahi, Usqbad Build Check Karanj |
| 14-payment-gateway-key | 50 % | 1/3 | Ruhul SE Pooch Lo Key Payment Gateway Kautest Ki Kehan Hai |
| 15-meeting-notes-jira | 67 % | 3/4 | meting K-Notes-Bedge-Due, or Action-Items-Jira-Main-Dal-Due. |
| 16-english-control | 109 % | 0/4 | प्लुज शेर देर्लीस नोट्स बफोर देक्लियंट क्लियन्ट अग्ट्ष्वर रेवेंद्वार से आप फेल्वेंटेः. |
| 17-hindi-control | 60 % | 0/0 | Aaj Khakam Ho Gaia, KAL Subah Bhatkar Tehan |

## small-q8_0:en

| Clip | WER | Key words | Heard |
| --- | --- | --- | --- |
| 01-lead-import-duplicate | 62 % | 2/3 | LeadImport main duplicate check Nahihoraha, same email SE do LeadBan Rahein |
| 02-p0-bug-qa | 82 % | 2/4 | Yep0 bug high, KALTAC QAP deploy cardina |
| 03-fix-email-compare | 25 % | 4/4 | Main LeadImportService main email compare fix car dunga |
| 04-prod-monday-uat | 33 % | 5/5 | Production PE Deploy Monday KO Karanj, Peli UAT PE Test Karlo |
| 05-invoice-api-timeout | 69 % | 3/5 | invoice API corresponds to Hutzlo A Rihai, Timeout Ho Rihai |
| 06-dashboard-filter | 58 % | 3/4 | -board PENIA filter chahi, date range or project K Hisab SE |
| 07-stored-procedure-null | 64 % | 4/4 | stored procedure main null value Arahihai, I-Li report Galad Arahihai |
| 08-client-update-today | 67 % | 3/3 | Priya, client KOAAJ Shemtak Update Bejdina |
| 09-merge-request-pushed | 45 % | 4/4 | merge request review Hougaia, main branch main push Cardia |
| 10-login-captcha | 85 % | 2/4 | log in page PE CapCHA, cab hi cab hi load nahi hoda, isco check Carlina |
| 11-sprint-stories-friday | 67 % | 4/4 | is sprint-maintained stories back-e-hine, Friday-TAC close-carny-hine. |
| 12-server-disk-full | 54 % | 4/5 | server-caught disk full-hogaia-tha, logs-delete-car-keyspace-bonedia |
| 13-angular-upgrade | 64 % | 3/4 | Angular Coversion upgrade Karnahi, Uskbad build check Karanj |
| 14-payment-gateway-key | 58 % | 2/3 | Rahul SE Pooch low-key payment gateway contest Kikehan High |
| 15-meeting-notes-jira | 92 % | 1/4 | Meeting KnotesBedgeDo, or ActionItemsGiraMainDalDo |
| 16-english-control | 9 % | 3/4 | Please share the release notes before the client call at 4. |
| 17-hindi-control | 60 % | 0/0 | Aaj Khakam Ho Gaia, KAL Subah Bhatkar Tehan |

## small-q8_0:auto

| Clip | WER | Key words | Heard |
| --- | --- | --- | --- |
| 01-lead-import-duplicate | 62 % | 2/3 | LeadImport main duplicate check Nahihoraha, same email SE do LeadBan Rahein |
| 02-p0-bug-qa | 82 % | 2/4 | Yep0 bug high, KALTAC QAP deploy cardina |
| 03-fix-email-compare | 25 % | 4/4 | Main LeadImportService main email compare fix car dunga |
| 04-prod-monday-uat | 33 % | 5/5 | Production PE Deploy Monday KO Karanj, Peli UAT PE Test Karlo |
| 05-invoice-api-timeout | 69 % | 3/5 | invoice API corresponds to Hutzlo A Rihai, Timeout Ho Rihai |
| 06-dashboard-filter | 58 % | 3/4 | -board PENIA filter chahi, date range or project K Hisab SE |
| 07-stored-procedure-null | 64 % | 4/4 | stored procedure main null value Arahihai, I-Li report Galad Arahihai |
| 08-client-update-today | 67 % | 3/3 | Priya, client KOAAJ Shemtak Update Bejdina |
| 09-merge-request-pushed | 45 % | 4/4 | merge request review Hougaia, main branch main push Cardia |
| 10-login-captcha | 85 % | 2/4 | log in page PE CapCHA, cab hi cab hi load nahi hoda, isco check Carlina |
| 11-sprint-stories-friday | 67 % | 4/4 | is sprint-maintained stories back-e-hine, Friday-TAC close-carny-hine. |
| 12-server-disk-full | 54 % | 4/5 | server-caught disk full-hogaia-tha, logs-delete-car-keyspace-bonedia |
| 13-angular-upgrade | 64 % | 3/4 | Angular Coversion upgrade Karnahi, Uskbad build check Karanj |
| 14-payment-gateway-key | 58 % | 2/3 | Rahul SE Pooch low-key payment gateway contest Kikehan High |
| 15-meeting-notes-jira | 92 % | 1/4 | Meeting KnotesBedgeDo, or ActionItemsGiraMainDalDo |
| 16-english-control | 9 % | 3/4 | Please share the release notes before the client call at 4. |
| 17-hindi-control | 60 % | 0/0 | Aaj Khakam Ho Gaia, KAL Subah Bhatkar Tehan |


## large-v3-turbo-q5_0:hi

| Clip | WER | Key words | Heard |
| --- | --- | --- | --- |
| 01-lead-import-duplicate | 94 % | 0/3 | LeadImportMainDuplicateCheckNahihoroha, same emailseduleadbanrahin |
| 02-p0-bug-qa | 91 % | 1/4 | YEP0, BugHigh, KALTAC QAPE Deploy Cardina |
| 03-fix-email-compare | 75 % | 3/4 | Main lead import service Main email compare fix cardunga |
| 04-prod-monday-uat | 33 % | 5/5 | Production PE Deploy Monday KO Carenge, PELI UAT PE Test Carlo |
| 05-invoice-api-timeout | 46 % | 5/5 | Invoice API Car Response, BAHUT, SLOW, A, RAH, HI, TIMEOUT, HO, RAH, HI |
| 06-dashboard-filter | 50 % | 4/4 | Dashboard PNIA filter CHI, date range or project K Hissab SE |
| 07-stored-procedure-null | 57 % | 4/4 | stored procedure main null value a Rehihi, I lie report galat a Rehihi |
| 08-client-update-today | 67 % | 3/3 | Priya, Client KOAJ Shimtak Update Bej Deena |
| 09-merge-request-pushed | 45 % | 4/4 | merge request review HoGaia, main branch main push cardia |
| 10-login-captcha | 54 % | 4/4 | Login Page PE CAPTCHA CABHI CABHI LOAD NA HI HOTA, ISCO CHECK CAROLINA |
| 11-sprint-stories-friday | 50 % | 4/4 | Is sprint main teen stories backie hine, Friday tack close carnie hine |
| 12-server-disk-full | 54 % | 4/5 | Server, Ka, Diskful, Ho, Gaia, Tha, Logs, Delete, Car, Key, Space, Bonadilla |
| 13-angular-upgrade | 36 % | 4/4 | Angular Ka version upgrade Karna high, usk bad build check Karange |
| 14-payment-gateway-key | 75 % | 2/3 | Rahul S.E. Puch, Low Key Payment Gateway, Contest Key Cahan High |
| 15-meeting-notes-jira | 50 % | 3/4 | Meeting Knotes Bej do, or Action Items Jira Main Dal do |
| 16-english-control | 9 % | 3/4 | Please share the release notes before the client call at 4 |
| 17-hindi-control | 70 % | 0/0 | Aaj Kakam Ho Gaia, KAL Sabah Baitkar Tehine |

## large-v3-turbo-q5_0:en

| Clip | WER | Key words | Heard |
| --- | --- | --- | --- |
| 01-lead-import-duplicate | 94 % | 0/3 | LeadImportMainDuplicateCheckNahihoroha, same emailseduleadbanrahin |
| 02-p0-bug-qa | 82 % | 2/4 | YEP 0 bug high, KALTAC QAPE deploy Cardina |
| 03-fix-email-compare | 62 % | 2/4 | Main leadImportService Main Email CompareFix Cardunga |
| 04-prod-monday-uat | 33 % | 5/5 | Production PE Deploy Monday KO Carenge, PELI UAT PE Test Carlo |
| 05-invoice-api-timeout | 46 % | 5/5 | Invoice API Car Response, BAHUT, SLOW, A, RAH, HI, TIMEOUT, HO, RAH, HI |
| 06-dashboard-filter | 50 % | 4/4 | Dashboard PNIA filter CHI, date range or project K Hissab SE |
| 07-stored-procedure-null | 57 % | 4/4 | stored procedure main null value a Rehihi, I lie report Galat a Rehihi |
| 08-client-update-today | 67 % | 3/3 | Priya, Client KOAJ Shimtak Update Bej Deena |
| 09-merge-request-pushed | 36 % | 4/4 | merge request review Ho Gaia, main branch main push cardia |
| 10-login-captcha | 54 % | 4/4 | Login Page PE CAPTCHA CABHI CABHI LOAD NA HI HOTA, ISCO CHECK CAROLINA |
| 11-sprint-stories-friday | 50 % | 4/4 | Is sprint main teen stories backie hein, Friday tack close carnie hein |
| 12-server-disk-full | 46 % | 5/5 | Server, QA, disk, full, ho, guia, tha, logs, delete, car, key, space, bonadilla |
| 13-angular-upgrade | 36 % | 4/4 | Angular Ka version upgrade Karna high, usk bad build check Karange |
| 14-payment-gateway-key | 67 % | 2/3 | Rahul S.E. Puch, Low Key Payment Gateway, Contest Key, Kahan High |
| 15-meeting-notes-jira | 50 % | 3/4 | Meeting Knotes Bej do, or Action Items Jira Main Dal do |
| 16-english-control | 9 % | 3/4 | Please share the release notes before the client call at 4 |
| 17-hindi-control | 60 % | 0/0 | Aaj Kakam Ho Gaya, KAL Sabah Baitkar Tejain |

