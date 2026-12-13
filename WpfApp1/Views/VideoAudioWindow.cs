using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GoPresenter.Helpers;
namespace GoPresenter.Views;

public sealed class VideoAudioWindow : Window
{
    public VideoAudioWindow()
    {
        AppIdentity.Apply(this); VideoAudioRouting.Load();
        Title="GoPresenter — Video audio output"; Width=600;Height=290; WindowStartupLocation=WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "Console.Navy");
        SetResourceReference(ForegroundProperty, "Console.Text");
        var panel=new StackPanel{Margin=new Thickness(22)}; Content=panel;
        panel.Children.Add(new TextBlock{Text="VIDEO AUDIO OUTPUT",FontSize=19,FontWeight=FontWeights.Bold});
        panel.Children.Add(new TextBlock{Text="Choose the speakers, TV, headphones or Bluetooth output for live video. Multiview and monitor previews remain muted.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,12)});
        var picker=new ComboBox{MinHeight=32}; panel.Children.Add(picker);
        var status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,0)};
        void Refresh() { try { var devices=VideoAudioRouting.Enumerate(); picker.ItemsSource=devices; picker.SelectedItem=devices.FirstOrDefault(d=>d.Id==VideoAudioRouting.Selected.Id)??devices[0]; } catch(Exception ex) { status.Text=ex.Message; } }
        var buttons=new WrapPanel{Margin=new Thickness(0,12,0,0)};panel.Children.Add(buttons);
        var apply=new Button{Content="Apply video output",Padding=new Thickness(12,6,12,6)};buttons.Children.Add(apply);
        apply.Click+=(_,_)=>{try { if(picker.SelectedItem is VideoAudioDevice device) VideoAudioRouting.Select(device); status.Text=VideoAudioRouting.Status; } catch(Exception ex) { status.Text=ex.Message; }};
        var refresh=new Button{Content="Refresh devices",Margin=new Thickness(10,0,0,0),Padding=new Thickness(12,6,12,6)};buttons.Children.Add(refresh);refresh.Click+=(_,_)=>Refresh();
        panel.Children.Add(status);Refresh();status.Text=VideoAudioRouting.Status;
    }
}
