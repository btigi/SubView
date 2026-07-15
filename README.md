# SubView

SubView is an application for viewing DKX/DKD archive files from the 2000 game Submarine Titans, developed by Ellipse Studios.

![screenshot showing output](resources/screenshot.png)

## Usage

1. Click **File → Open** to select a `.dkx` or `.dkd` file (the matching pair file must be in the same directory), or pass one as a command-line argument
2. Browse the archive contents in the left-hand treeview (grouped by type)
3. Click on a file to view its contents in the right-hand panel
4. Right-click a file in the left-hand treeview to extract it

For PIC and SPR graphics, place 256-colour palette BMPs in the application's `palette` folder, or select a BMP entry from the open archive.

## Requirements

- .NET 10.0
- Windows OS

## Compiling

To clone and run this application, you'll need [Git](https://git-scm.com) and [.NET](https://dotnet.microsoft.com/) installed on your computer. From your command line:

```
# Clone this repository and the format library as siblings
$ git clone https://github.com/btigi/SubView
$ git clone https://github.com/btigi/iiAirplaneDwarf

# Go into the repository
$ cd SubView/src

# Build the app
$ dotnet build
```

## Licencing

SubView is licensed under the MIT license. Full licence details are available in license.md
