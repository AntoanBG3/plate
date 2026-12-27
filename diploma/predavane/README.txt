PLATE
Система за проследяване на тренировки и хранене с интелигентен анализ

Хранилище: https://github.com/AntoanBG3/plate (клон diploma)


СЪДЪРЖАНИЕ

1_Zapiska        дипломната записка (.docx и .pdf)
2_Prezentatsiya  презентацията за защитата (.pptx и .pdf)
3_Izhoden_kod    изходният код, без папките bin и obj
4_Baza_danni     резервно копие на базата с тестовите данни (plate_demo.sql)


КАКВО Е НУЖНО

- Docker (под Windows и macOS: Docker Desktop, пуснат предварително)
- .NET 10 SDK
- Git Bash, само под Windows (инсталира се с Git)
- Интернет само при първото стартиране


СТАРТИРАНЕ

1. Копирайте папката 3_Izhoden_kod на компютъра.
2. Отворете терминал (под Windows: Git Bash) в нея и изпълнете:

   bash tools/demo/run.sh

3. Отворете http://localhost:5130 в браузъра.

Скриптът пуска базата от данни, създава таблиците и акаунтите и зарежда
примерни данни за последните четири седмици до днешния ден. Ctrl+C спира
приложението. С "bash tools/demo/run.sh --reset" се започва с празна база.


ТЕСТОВИ АКАУНТИ

Паролата за всички е DemoPlate2026!

Потребител      demo@plate.local      четири седмици тренировки, храна и тегло
Потребител      student2@plate.local  празен акаунт със заявка за треньор
Треньор         trainer@plate.local   програми, възложени на други потребители
Администратор   admin@plate.local     потребители и общи каталози

Областта /admin се отключва с ключ за достъп (passkey). Влезте като
администратор и го добавете от Настройки -> Вход и сигурност.


БАЗАТА ОТ РЕЗЕРВНОТО КОПИЕ

За обикновено стартиране копието не е нужно, защото скриптът сам зарежда
данните. За да се възстанови в нова база, в папката 3_Izhoden_kod:

   docker compose -f docker/docker-compose.dev.yml up -d --wait db
   docker compose -f docker/docker-compose.dev.yml exec -T db createdb -U gym plate_kopie
   docker compose -f docker/docker-compose.dev.yml exec -T db psql -q -U gym -d plate_kopie < ../4_Baza_danni/plate_demo.sql
