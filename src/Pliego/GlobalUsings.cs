// WPF quita System.IO de los using implícitos (choca con System.Windows.Shapes.Path).
// Aquí lo añadimos para todo el proyecto; en el código no usamos Shapes.Path.
global using System.IO;
