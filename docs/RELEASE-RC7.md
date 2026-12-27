## Редактор экрана 0.3.0-rc.7 · Windows x64

Предварительная сборка для тестеров с доступом к репозиторию. Если датчик пропустил показание температуры CPU, RC7 делает ещё одну попытку через 100 мс при условии, что предыдущий замер к этому моменту всё ещё действителен. При повторном пропуске появляется прочерк. Срок действия старого значения не продлевается.

**[Скачать ScreenEditor-0.3.0-rc.7-win-x64.zip](https://github.com/yoursauze/thermalright-cpu-screen/releases/download/v0.3.0-rc.7/ScreenEditor-0.3.0-rc.7-win-x64.zip)**

SHA-256 `59E516DB12248C5E0E4AC48950DC7CF53AB60E434680A4E4C18A2761ADC4E3D1`

У `ScreenEditor.exe` нет цифровой подписи. Откройте PowerShell в папке с ZIP и сравните результат с SHA-256 выше. Если суммы различаются, не запускайте сборку.

```powershell
(Get-FileHash -Algorithm SHA256 -LiteralPath '.\ScreenEditor-0.3.0-rc.7-win-x64.zip').Hash
```

Нужны **Windows x64** и видеодрайвер с **OpenGL 3.3**. В архив входит .NET Desktop Runtime 8.0.31.

1. Распакуйте ZIP целиком и откройте `Demo.cmd`. Появится сцена с часами и музыкой. Демо обходится без USB и не сохраняет изменения.
2. Для проверки без игры откройте `Triggers.cmd`. В карточке CS2 нажмите **Имитировать запуск**. Включится игровой режим, вода поднимется до 80 %. Нажмите **Завершить проверку** и проверьте возврат прежней раскладки.
3. Для своего профиля запустите `ScreenEditor.exe`. По умолчанию показан пример. Для реальных показаний выберите **Сцена → Данные CPU → Датчики**.

**Ограничения.** Одновременно работает один выход. Поддерживаются Jungle Leopard Pro Flow 360, Interstellar V4, Thermalright PM128 SUB1 и дополнительный монитор Windows в режиме расширения. Вывода сцены на Cougar и MC-3 нет. Игровой FPS требует доступа PresentMon к ETW. При выборе погоды по координатам редактор отправляет их в Open-Meteo.

[Первый запуск](https://github.com/yoursauze/thermalright-cpu-screen/blob/main/docs/START.md) · [Справка](https://github.com/yoursauze/thermalright-cpu-screen/blob/main/docs/HELP.md) · [Дисплеи](https://github.com/yoursauze/thermalright-cpu-screen/blob/main/docs/DISPLAYS.md) · [Пример сцены](https://github.com/yoursauze/thermalright-cpu-screen/blob/main/docs/preview.png)
