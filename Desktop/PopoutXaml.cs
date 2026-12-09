// The Desktop pop-out layout and theme as framework-only XAML text: parsed with XamlReader at run time, so there is no
// compiled XAML, no Application object and no pack URI (nothing that breaks when the plugin is hot-reloaded).
// The palette is PrimeTheme's (Shared\PrimeTheme.cs PrimeColors) as WPF brushes; the layout only names things, and
// PopoutWindow attaches every event and our own types (LineBlock) in code.
namespace PrimeChat.Desktop;

internal static class PopoutXaml
{
    public const string Theme = """
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
    <!-- PrimeTheme palette (Shared/PrimeTheme.cs PrimeColors), as WPF brushes -->
    <SolidColorBrush x:Key="Panel" Color="#24211E"/>
    <SolidColorBrush x:Key="PanelRaised" Color="#34302B"/>
    <SolidColorBrush x:Key="PanelPopup" Color="#181614"/>
    <SolidColorBrush x:Key="PanelBorder" Color="#2EFFFFFF"/>
    <SolidColorBrush x:Key="Inset" Color="#1A140F"/>
    <SolidColorBrush x:Key="Text" Color="#EEE1C5"/>
    <SolidColorBrush x:Key="TextBright" Color="#FFFFFF"/>
    <SolidColorBrush x:Key="Muted" Color="#A0A0A0"/>
    <SolidColorBrush x:Key="Gold" Color="#D8BB7D"/>
    <SolidColorBrush x:Key="GoldBright" Color="#F3CC64"/>
    <SolidColorBrush x:Key="Accent" Color="#79C7EC"/>
    <SolidColorBrush x:Key="Focus" Color="#4CBEFF"/>
    <SolidColorBrush x:Key="Good" Color="#97DC60"/>
    <SolidColorBrush x:Key="Warn" Color="#F5EB67"/>
    <SolidColorBrush x:Key="Bad" Color="#E9624C"/>
    <SolidColorBrush x:Key="Button" Color="#494949"/>
    <SolidColorBrush x:Key="ButtonHovered" Color="#5B5B5B"/>
    <SolidColorBrush x:Key="Tab" Color="#525152"/>
    <SolidColorBrush x:Key="TabActive" Color="#2A2622"/>
    <SolidColorBrush x:Key="Selection" Color="#4D0192FF"/>

    <Style TargetType="ToolTip">
      <Setter Property="Background" Value="{StaticResource PanelPopup}"/>
      <Setter Property="Foreground" Value="{StaticResource Text}"/>
      <Setter Property="BorderBrush" Value="{StaticResource Gold}"/>
    </Style>

    <Style x:Key="PrimeButton" TargetType="ButtonBase">
      <Setter Property="Foreground" Value="{StaticResource Text}"/>
      <Setter Property="Background" Value="{StaticResource Button}"/>
      <Setter Property="BorderBrush" Value="{StaticResource PanelBorder}"/>
      <Setter Property="Padding" Value="10,3"/>
      <Setter Property="Margin" Value="4,0,0,0"/>
      <Setter Property="Cursor" Value="Hand"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="ButtonBase">
            <Border x:Name="b" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
                    BorderThickness="1" CornerRadius="4" Padding="{TemplateBinding Padding}">
              <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True">
                <Setter TargetName="b" Property="Background" Value="{StaticResource ButtonHovered}"/>
              </Trigger>
              <Trigger Property="IsKeyboardFocused" Value="True">
                <Setter TargetName="b" Property="BorderBrush" Value="{StaticResource Focus}"/>
              </Trigger>
              <Trigger Property="ToggleButton.IsChecked" Value="True">
                <Setter TargetName="b" Property="BorderBrush" Value="{StaticResource Gold}"/>
                <Setter Property="Foreground" Value="{StaticResource GoldBright}"/>
              </Trigger>
              <Trigger Property="IsEnabled" Value="False">
                <Setter Property="Foreground" Value="{StaticResource Muted}"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key="TabButton" TargetType="RadioButton">
      <Setter Property="Foreground" Value="{StaticResource Text}"/>
      <Setter Property="Background" Value="{StaticResource Tab}"/>
      <Setter Property="Padding" Value="10,4"/>
      <Setter Property="Margin" Value="0,0,2,0"/>
      <Setter Property="Cursor" Value="Hand"/>
      <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="RadioButton">
            <Border x:Name="b" Background="{TemplateBinding Background}" CornerRadius="4,4,0,0" Padding="{TemplateBinding Padding}">
              <Grid>
                <ContentPresenter VerticalAlignment="Center"/>
                <Border x:Name="line" Height="2" VerticalAlignment="Bottom" Margin="0,0,0,-4" Background="Transparent"/>
              </Grid>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsChecked" Value="True">
                <Setter TargetName="b" Property="Background" Value="{StaticResource TabActive}"/>
                <Setter TargetName="line" Property="Background" Value="{StaticResource Gold}"/>
                <Setter Property="Foreground" Value="{StaticResource GoldBright}"/>
              </Trigger>
              <Trigger Property="IsMouseOver" Value="True">
                <Setter Property="Foreground" Value="{StaticResource TextBright}"/>
              </Trigger>
              <Trigger Property="IsKeyboardFocused" Value="True">
                <Setter TargetName="b" Property="BorderBrush" Value="{StaticResource Focus}"/>
                <Setter TargetName="b" Property="BorderThickness" Value="1"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <!-- a slim dark scroll bar (the Windows default is light) -->
    <Style TargetType="ScrollBar">
      <Setter Property="Width" Value="10"/>
      <Setter Property="MinWidth" Value="10"/>
      <Setter Property="Background" Value="Transparent"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="ScrollBar">
            <Border Background="{TemplateBinding Background}">
              <Track x:Name="PART_Track" IsDirectionReversed="True">
                <Track.DecreaseRepeatButton>
                  <RepeatButton Command="ScrollBar.PageUpCommand" Opacity="0" Focusable="False"/>
                </Track.DecreaseRepeatButton>
                <Track.IncreaseRepeatButton>
                  <RepeatButton Command="ScrollBar.PageDownCommand" Opacity="0" Focusable="False"/>
                </Track.IncreaseRepeatButton>
                <Track.Thumb>
                  <Thumb>
                    <Thumb.Template>
                      <ControlTemplate TargetType="Thumb">
                        <Border x:Name="t" Background="#7F6745" CornerRadius="4" Margin="2,0"/>
                        <ControlTemplate.Triggers>
                          <Trigger Property="IsMouseOver" Value="True">
                            <Setter TargetName="t" Property="Background" Value="#D8BB7D"/>
                          </Trigger>
                        </ControlTemplate.Triggers>
                      </ControlTemplate>
                    </Thumb.Template>
                  </Thumb>
                </Track.Thumb>
              </Track>
            </Border>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
      <Style.Triggers>
        <Trigger Property="Orientation" Value="Horizontal">
          <Setter Property="Width" Value="Auto"/>
          <Setter Property="MinWidth" Value="0"/>
          <Setter Property="Height" Value="6"/>
          <Setter Property="MinHeight" Value="6"/>
          <Setter Property="Template">
            <Setter.Value>
              <ControlTemplate TargetType="ScrollBar">
                <Track x:Name="PART_Track">
                  <Track.Thumb>
                    <Thumb>
                      <Thumb.Template>
                        <ControlTemplate TargetType="Thumb">
                          <Border Background="#7F6745" CornerRadius="3"/>
                        </ControlTemplate>
                      </Thumb.Template>
                    </Thumb>
                  </Track.Thumb>
                </Track>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
        </Trigger>
      </Style.Triggers>
    </Style>

    <Style x:Key="PrimeBox" TargetType="TextBox">
      <Setter Property="Background" Value="{StaticResource Inset}"/>
      <Setter Property="Foreground" Value="{StaticResource Text}"/>
      <Setter Property="CaretBrush" Value="{StaticResource GoldBright}"/>
      <Setter Property="SelectionBrush" Value="{StaticResource Focus}"/>
      <Setter Property="BorderBrush" Value="{StaticResource PanelBorder}"/>
      <Setter Property="Padding" Value="4,3"/>
      <Style.Triggers>
        <Trigger Property="IsKeyboardFocused" Value="True">
          <Setter Property="BorderBrush" Value="{StaticResource Gold}"/>
        </Trigger>
      </Style.Triggers>
    </Style>
</ResourceDictionary>
""";

    public const string Layout = """
  <DockPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" LastChildFill="True" Margin="6">

    <!-- top: tabs on the left, tools on the right -->
    <Grid DockPanel.Dock="Top" Margin="0,0,0,4">
      <Grid.ColumnDefinitions>
        <ColumnDefinition Width="*"/>
        <ColumnDefinition Width="Auto"/>
      </Grid.ColumnDefinitions>
      <ScrollViewer HorizontalScrollBarVisibility="Auto" VerticalScrollBarVisibility="Disabled" Focusable="False">
        <StackPanel x:Name="TabStrip" Orientation="Horizontal"/>
      </ScrollViewer>
      <StackPanel Grid.Column="1" Orientation="Horizontal" VerticalAlignment="Center">
        <Button x:Name="SearchButton" Style="{DynamicResource PrimeButton}" Content="Search"
                ToolTip="Search this tab (Ctrl+F)"/>
        <ToggleButton x:Name="TopButton" Style="{DynamicResource PrimeButton}" Content="On top"
                      ToolTip="Always on top: keep this window above the game"/>
      </StackPanel>
    </Grid>
    <Border DockPanel.Dock="Top" Height="1" Background="{DynamicResource Gold}" Opacity="0.45" Margin="0,0,0,4"/>

    <!-- search row (Ctrl+F) -->
    <Grid x:Name="SearchRow" DockPanel.Dock="Top" Visibility="Collapsed" Margin="0,0,0,4">
      <Grid.ColumnDefinitions>
        <ColumnDefinition Width="*"/>
        <ColumnDefinition Width="Auto"/>
        <ColumnDefinition Width="Auto"/>
      </Grid.ColumnDefinitions>
      <TextBox x:Name="SearchBox" Style="{DynamicResource PrimeBox}"
               ToolTip="Shows only lines in this tab that contain this. Esc closes."/>
      <Button x:Name="OlderButton" Grid.Column="1" Style="{DynamicResource PrimeButton}" Content="Older history"
              ToolTip="Search the saved chat history on this PC (the last 60 days by default)"/>
      <Button x:Name="CloseSearchButton" Grid.Column="2" Style="{DynamicResource PrimeButton}" Content="Close"/>
    </Grid>

    <!-- bottom: status, then the input row -->
    <TextBlock x:Name="StatusText" DockPanel.Dock="Bottom" Margin="2,4,2,0" FontSize="12" TextWrapping="Wrap"
               Foreground="{DynamicResource Muted}"/>
    <Grid DockPanel.Dock="Bottom" Margin="0,4,0,0">
      <Grid.ColumnDefinitions>
        <ColumnDefinition Width="Auto"/>
        <ColumnDefinition Width="Auto"/>
        <ColumnDefinition Width="*"/>
      </Grid.ColumnDefinitions>
      <Button x:Name="ChannelButton" Style="{DynamicResource PrimeButton}" Margin="0,0,4,0" MinWidth="90"
              ToolTip="Channel. In the input box: Tab next channel, Shift+Tab previous."/>
      <TextBox x:Name="TellBox" Grid.Column="1" Style="{DynamicResource PrimeBox}" Width="170" Margin="0,0,4,0" MaxLength="64"
               Visibility="Collapsed" ToolTip="Who gets the tell: First Last (or First Last@World)"/>
      <TextBox x:Name="InputBox" Grid.Column="2" Style="{DynamicResource PrimeBox}" MaxLength="1000"
              
               ToolTip="Type and press Enter to send. Only Enter sends; nothing is sent by itself."/>
    </Grid>

    <!-- the feed -->
    <Border Background="{DynamicResource Inset}" BorderBrush="{DynamicResource PanelBorder}" BorderThickness="1" CornerRadius="3">
      <Grid>
        <ListBox x:Name="Feed" Background="Transparent" BorderThickness="0" Foreground="{DynamicResource Text}"
                 ScrollViewer.HorizontalScrollBarVisibility="Disabled"
                 VirtualizingPanel.IsVirtualizing="True" VirtualizingPanel.VirtualizationMode="Recycling"
                 VirtualizingPanel.ScrollUnit="Pixel" SelectionMode="Extended">
          <ListBox.ItemContainerStyle>
            <Style TargetType="ListBoxItem">
              <Setter Property="Padding" Value="4,1"/>
              <Setter Property="HorizontalContentAlignment" Value="Stretch"/>
              <Setter Property="Template">
                <Setter.Value>
                  <ControlTemplate TargetType="ListBoxItem">
                    <Border x:Name="b" Background="Transparent" Padding="{TemplateBinding Padding}">
                      <ContentPresenter/>
                    </Border>
                    <ControlTemplate.Triggers>
                      <Trigger Property="IsSelected" Value="True">
                        <Setter TargetName="b" Property="Background" Value="{DynamicResource Selection}"/>
                      </Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
          </ListBox.ItemContainerStyle>
        </ListBox>
        <TextBlock x:Name="EmptyText" HorizontalAlignment="Center" VerticalAlignment="Center" TextWrapping="Wrap"
                   TextAlignment="Center" Margin="20" Foreground="{DynamicResource Muted}"/>
      </Grid>
    </Border>
  </DockPanel>
""";
}
