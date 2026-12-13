# GoPresenter 1.0.71

Scripture Search now prioritizes full phrases typed in the search field. Words must appear together and in the same order within a verse; case and punctuation do not matter. For example, `For God so loved the world` finds the matching verse without mixing in verses where those words are scattered.

Put double quotes around a phrase, such as `"the Lord is my shepherd"`, to require an exact phrase match. If no verse contains it, Search says so instead of showing loosely related results. For an unquoted phrase with no exact match, Search keeps the existing all-words and closest-match behavior and labels the result accordingly. Single words and references such as `jn 3:16` continue to work.

This release searches inside individual verses; it does not yet join a phrase that crosses a verse boundary. Results remain limited to the selected Bible translation and versions available on this computer. Internet access may be needed to seed a translation that has not been downloaded.

The Windows portable package remains `GoPresenter.exe` plus `Assets`. The installer release folder contains `GoPresenterInstaller.exe` and `GoPresenterSetup.msi`. The installer is unsigned until a code signing certificate is supplied. Test the audience display and selected translation before a live service.
